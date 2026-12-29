using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DejaVid.App.Services;

/// <summary>
/// Safe Windows shell actions: Recycle Bin deletion, Quarantine move, default player open,
/// Reveal in Explorer, and native multi-select Explorer folder picker (supports Ctrl+A & remembers last directory).
/// </summary>
public static class WindowsShellService
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_SILENT = 0x0004;

    private const uint FOS_PICKFOLDERS = 0x00000020;
    private const uint FOS_FORCEFILESYSTEM = 0x00000040;
    private const uint FOS_ALLOWMULTISELECT = 0x00000200;
    private const uint FOS_PATHMUSTEXIST = 0x00000800;
    private const uint SIGDN_FILESYSPATH = 0x80058000;
    private const int ERROR_CANCELLED = unchecked((int)0x800704C7);

    private static readonly Guid FolderPickerClientGuid = new("D9B84A2C-7E61-4F3B-A21C-5E489D12DE1A");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public nint hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public nint hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT fileOp);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        nint pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

    [ComImport]
    [Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    private class FileOpenDialogCom
    {
    }

    [ComImport]
    [Guid("d57c7288-d4ad-4768-be02-9d969532d960")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialog
    {
        [PreserveSig] int Show(nint hwndOwner);
        void SetFileTypes(uint cFileTypes, nint rgFilterSpec);
        void SetFileTypeIndex(uint iFileType);
        void GetFileTypeIndex(out uint piFileType);
        void Advise(nint pfde, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOptions(uint fos);
        void GetOptions(out uint pfos);
        void SetDefaultFolder(IShellItem psi);
        void SetFolder(IShellItem psi);
        void GetFolder(out IShellItem ppsi);
        void GetCurrentSelection(out IShellItem ppsi);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        void GetResult(out IShellItem ppsi);
        void AddPlace(IShellItem psi, uint fdap);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        void Close(int hr);
        void SetClientGuid(ref Guid guid);
        void ClearClientData();
        void SetFilter(nint pFilter);
        void GetResults(out IShellItemArray ppenum);
        void GetSelectedItems(out IShellItemArray ppsai);
    }

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint pbc, ref Guid bhid, ref Guid riid, out nint ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport]
    [Guid("b63ea76d-1f85-456f-a19c-48159efa858b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        void BindToHandler(nint pbc, ref Guid bhid, ref Guid riid, out nint ppv);
        void GetPropertyStore(int flags, ref Guid riid, out nint ppv);
        void GetPropertyDescriptionList(nint keyType, ref Guid riid, out nint ppv);
        void GetAttributes(int attribFlags, uint sfgaoMask, out uint psfgaoAttribs);
        void GetCount(out uint pdwNumItems);
        void GetItemAt(uint dwIndex, out IShellItem ppsi);
    }

    /// <summary>
    /// Opens the native Windows Explorer folder picker with multi-select enabled (Ctrl+A selects all folders in the view).
    /// Restores <paramref name="initialFolder"/> if it exists and outputs <paramref name="lastViewedFolder"/> so the next open stays on the same page.
    /// </summary>
    public static IReadOnlyList<string> PickFolders(
        nint ownerHwnd,
        string? initialFolder,
        out string? lastViewedFolder)
    {
        lastViewedFolder = initialFolder;
        var results = new List<string>();
        var dialog = (IFileOpenDialog)new FileOpenDialogCom();

        try
        {
            var clientGuid = FolderPickerClientGuid;
            dialog.SetClientGuid(ref clientGuid);
            dialog.SetTitle("Select Folder(s) to Scan (Ctrl+A to select all)");
            dialog.SetOkButtonLabel("Add Folder(s)");

            dialog.GetOptions(out var options);
            dialog.SetOptions(options | FOS_PICKFOLDERS | FOS_ALLOWMULTISELECT | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);

            if (!string.IsNullOrWhiteSpace(initialFolder) && Directory.Exists(initialFolder))
            {
                var shellItemGuid = typeof(IShellItem).GUID;
                if (SHCreateItemFromParsingName(initialFolder, nint.Zero, ref shellItemGuid, out var startItem) == 0 && startItem is not null)
                {
                    try
                    {
                        dialog.SetFolder(startItem);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(startItem);
                    }
                }
            }

            var hr = dialog.Show(ownerHwnd);

            // Capture the directory Explorer was viewing even if the user navigated before clicking OK or Cancel
            try
            {
                dialog.GetFolder(out var viewedItem);
                if (viewedItem is not null)
                {
                    try
                    {
                        viewedItem.GetDisplayName(SIGDN_FILESYSPATH, out var viewedPath);
                        if (!string.IsNullOrWhiteSpace(viewedPath) && Directory.Exists(viewedPath))
                        {
                            lastViewedFolder = viewedPath;
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(viewedItem);
                    }
                }
            }
            catch
            {
                // Non-filesystem virtual folder (e.g., This PC) — keep previous path
            }

            if (hr == ERROR_CANCELLED || hr != 0)
            {
                return results;
            }

            dialog.GetResults(out var itemArray);
            if (itemArray is not null)
            {
                try
                {
                    itemArray.GetCount(out var count);
                    for (uint i = 0; i < count; i++)
                    {
                        itemArray.GetItemAt(i, out var item);
                        if (item is null) continue;
                        try
                        {
                            item.GetDisplayName(SIGDN_FILESYSPATH, out var path);
                            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                            {
                                results.Add(path);
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(item);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(itemArray);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(dialog);
        }

        return results;
    }

    public static bool MoveToRecycleBin(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return false;
        }

        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = filePath + '\0' + '\0',
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT
        };

        return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
    }

    public static string MoveToQuarantine(string filePath, string quarantineFolder)
    {
        Directory.CreateDirectory(quarantineFolder);
        var fileName = Path.GetFileName(filePath);
        var target = Path.Combine(quarantineFolder, fileName);

        var counter = 1;
        while (File.Exists(target))
        {
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var ext = Path.GetExtension(fileName);
            target = Path.Combine(quarantineFolder, $"{stem}_{counter++}{ext}");
        }

        File.Move(filePath, target);
        return target;
    }

    public static void OpenWithDefaultApp(string filePath)
    {
        if (!File.Exists(filePath)) return;
        Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
    }

    public static void RevealInExplorer(string filePath)
    {
        if (!File.Exists(filePath)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
    }
}

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DejaVid.App.Services;

/// <summary>
/// Safe Windows shell file actions: Recycle Bin deletion, Quarantine move, default player open, and Reveal in Explorer.
/// </summary>
public static class WindowsShellService
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_SILENT = 0x0004;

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

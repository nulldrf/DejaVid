<p>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="src/DejaVid.App/Assets/dejavid-logo-dark.svg" />
    <source media="(prefers-color-scheme: light)" srcset="src/DejaVid.App/Assets/dejavid-logo-light.svg" />
    <img alt="DejaVid" src="src/DejaVid.App/Assets/dejavid-logo-light.svg" height="56" />
  </picture>
</p>

Content-based duplicate video finder for **Windows 10 (1809+) and Windows 11**, built with **C# / .NET 10 (LTS)** and **WinUI 3 (Windows App SDK)** Fluent Design.

## Features
- **Multi-stage detection (optional pre-scan toggles):**
  - **Exact Duplicates:** size bucket → 64 KB head+tail partial SHA-256 → full SHA-256
  - **Visual Match:** resolution-independent 64-bit `dHash` (detects 4K ↔ 540p, renamed, re-encoded, different containers)
  - **Mirrored / Flipped Check:** detects horizontally flipped copies in memory with zero extra `ffmpeg` decode passes
  - **Watermark-Tolerant Mode:** crops outer 10% border before hashing
  - **Trimmed / Partial Clip Match:** denser sampling + sliding-window subsequence comparison
  - **Audio Fingerprint Match:** optional `fpcalc` (Chromaprint) matching
- **Scan Time Range:** scan the full video, start after `mm:ss` (skip intros), or inspect a custom `mm:ss` → `mm:ss` window, with configurable short-video fallback.
- **CPU / GPU Decode Mode:** `Auto (d3d11va)` with automatic per-file CPU fallback, `CPU Only`, or `GPU Preferred`.
- **Hybrid `ffmpeg` Engine:** lean built-in decoder-only `ffmpeg-lite` for everyday formats + optional `ffmpeg-full` fallback for rare extensions.
- **Fast Rescans:** SQLite cache (`videos` + `fingerprints(path, options_key)`) skips unchanged files and isolates cached hashes per scan time range / crop setting.
- **Safety-First Cleanup:** never auto-deletes; recommends highest-quality copy and moves selected files to the Windows Recycle Bin or a Quarantine folder.

## Solution Layout
- `src/DejaVid.Core` — UI-free scanning, caching, matching, and export engine (`net10.0`, cross-platform testable)
- `src/DejaVid.App` — Windows 10/11 WinUI 3 Fluent Design desktop application (`net10.0-windows10.0.19041.0`)
- `tests/DejaVid.Core.Tests` — Unit & end-to-end `ffmpeg` video integration tests

## Building & Testing
- **Core engine & tests (Windows or Linux):**
  ```bash
  dotnet test tests/DejaVid.Core.Tests/DejaVid.Core.Tests.csproj
  ```
- **WinUI 3 desktop app (Windows 10/11 + Visual Studio 2022 with Windows App SDK):**
  Open `DejaVid.sln`, select `x64`, and run `DejaVid.App`.

## Credits & Acknowledgements
DejaVid is an independent clean-room implementation inspired by and built on top of great open-source work:

### Prior Art & Inspiration
- **[Video Duplicate Finder](https://github.com/0x90d/videoduplicatefinder)** (`0x90d`) — pioneering open-source perceptual duplicate video finder that proved visual frame-matching across resolutions and formats.
- **[Czkawka](https://github.com/qarmin/czkawka)** (`qarmin`) — fast multi-stage duplicate & similar media cleaner that popularized cached rescans and clear duplicate triage.
- **[dupeGuru](https://github.com/arsenetar/dupeguru)** (`arsenetar`) — classic fuzzy duplicate file finder.

### Algorithms & Core Open-Source Dependencies
- **[FFmpeg](https://ffmpeg.org/)** — video demuxing, decoding, hardware acceleration (`d3d11va`), scaling, and 3-frame preview strip generation (and **[Gyan.dev FFmpeg Builds](https://www.gyan.dev/ffmpeg/builds/)** for optional Windows `ffmpeg-full` / CI builds).
- **[Chromaprint (`fpcalc`)](https://acoustid.org/chromaprint)** — optional audio fingerprinting engine.
- **dHash (Difference Hash)** — perceptual image hashing algorithm popularized by Neal Krawetz ([Hacker Factor](https://www.hackerfactor.com/blog/index.php?/archives/529-Kind-of-Like-That.html)).
- **[Windows App SDK / WinUI 3](https://github.com/microsoft/WindowsAppSDK)** & **[CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)** — Windows 10/11 Fluent Design UI framework and MVVM toolkit.
- **[SQLite](https://www.sqlite.org/)** & **[Microsoft.Data.Sqlite](https://github.com/dotnet/efcore)** — local fingerprint caching database.

## License
Licensed under the **GNU Affero General Public License v3.0 (AGPL-3.0)** — see [LICENSE](LICENSE).

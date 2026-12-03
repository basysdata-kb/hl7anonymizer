# HL7 Anonymizer

A lightweight, 100% local desktop application for inspecting and deterministically anonymizing patient data in HL7 v2 messages (`.hl7`, `.txt`), built with **.NET 10** and **Photino.NET**.

## Download

- **Windows (`x64`, signed standalone `.exe`)**: [Hl7AnonymizerApp.exe (latest)](https://github.com/basysdata-kb/hl7anonymizer/releases/latest/download/Hl7AnonymizerApp.exe)
- **Linux (`x86_64` AppImage)**: [Hl7Anonymizer-x86_64.AppImage (latest)](https://github.com/basysdata-kb/hl7anonymizer/releases/latest/download/Hl7Anonymizer-x86_64.AppImage)
- **All releases & release notes**: [GitHub Releases](https://github.com/basysdata-kb/hl7anonymizer/releases)

## Features

- **100% Local & Offline Processing**: All HL7 parsing, anonymization, and file export run strictly on your machine in memory and local folders — no data is ever uploaded or sent to external services.
- **Deterministic Anonymization (Bogus + SHA-256)**: Identical original values are seeded via SHA-256 and always produce the exact same synthetic Bogus replacement across messages, segments, and runs — preserving referential consistency across test datasets.
- **Interactive HL7 Inspector**:
  - Segment & field drill-down viewer (`HL7 Preview (After)` and `HL7 (Original)`) with PID highlighting and click/hover field-path inspection.
  - Side-by-side `Before / After (Text)` view (with long binary fields safely truncated for display).
  - `Replacements` table listing every HL7 path, original value, and anonymized value.
- **Configurable Fields & Per-User Settings**:
  - `PID-5` Patient Name (on by default)
  - `PID-6` Maiden Name (on by default)
  - `PID-7` Birth Date (on by default, preserving `yyyyMMdd` format and timestamp length)
  - `PID-11` Address (on by default)
  - `PID-13` Phone / Email (optional; preserves XTN codes like `PRN`, `PH`, `CP`, `NET`, `Internet`)
  - `ORC-10`, `ORC-12`, `OBR-16` Ordering / Entering Providers (optional; replaces person names while keeping numeric IDs)
  - `OBR-28` Result Copies To (optional)
  - Settings persist automatically per user (`%LOCALAPPDATA%\Hl7AnonymizerApp\settings.json` on Windows, `$XDG_DATA_HOME/hl7anonymizer/settings.json` on Linux).
- **PDF & Binary OBX Stripping**: Detects embedded PDFs (`JVBERi...`), `PDF`/`ED`/`AP` OBX segments, and long Base64 payloads, with three modes:
  1. **Remove segment completely** (default)
  2. **Replace with placeholder** (`[BINARY_<TYPE>_REMOVED]`)
  3. **Keep unchanged**
- **Batch Queue & Safe Export**: Drag & drop files anywhere into the window, pick individual files, or load entire folders recursively. Export to a separate output folder (preserving relative subfolders) or explicitly overwrite originals. Preserves original file encoding (`UTF-8`, `UTF-8-BOM`, or `ISO-8859-1`).
- **CLI Smoke Test (`--self-test`)**: Run headless validation and anonymization statistics from the command line without opening a window.

## Project Layout

```text
├── Hl7Anonymizer.slnx
├── LICENSE
├── README.md
├── THIRD-PARTY-NOTICES.md
├── scripts/
│   └── pack-linux.sh
├── src/
│   └── Hl7AnonymizerApp/
│       ├── Anonymization/
│       │   ├── Hl7Anonymizer.cs
│       │   └── Hl7PathReader.cs
│       ├── wwwroot/
│       │   └── index.html
│       ├── Hl7AnonymizerApp.csproj
│       ├── Program.cs
│       ├── app.ico
│       └── anonymizer.png
└── tests/
    └── Hl7AnonymizerApp.Tests/
        ├── Hl7AnonymizerApp.Tests.csproj
        └── Hl7AnonymizerTests.cs
```

## Building & Running from Source

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/) (or Podman with `mcr.microsoft.com/dotnet/sdk:10.0`)
- On Windows: WebView2 Runtime (built into Windows 10/11)
- On Linux: glibc 2.38+ (Ubuntu 24.04+, Debian 13+, Fedora 39+), WebKitGTK 4.1 (`libwebkit2gtk-4.1-0`), GTK 3 (`libgtk-3-0`), `libnotify4`, and FUSE 2 (`libfuse2` / `libfuse2t64`) if running AppImages directly without `--appimage-extract-and-run`.

### Run Tests

```sh
dotnet test
```

### Build Windows Self-Contained Single-File Executable

```sh
dotnet publish src/Hl7AnonymizerApp/Hl7AnonymizerApp.csproj \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -o dist-win
```

### Build Linux AppImage (via Podman)

Everything runs inside a throw-away `mcr.microsoft.com/dotnet/sdk:10.0` container — nothing needs to be installed on the host:

```sh
./scripts/pack-linux.sh
# Output: dist-linux/Hl7Anonymizer-x86_64.AppImage
```

### Headless CLI Smoke Test (`--self-test`)

```sh
# With the AppImage:
./dist-linux/Hl7Anonymizer-x86_64.AppImage --appimage-extract-and-run --self-test sample.hl7

# Or with dotnet run:
dotnet run --project src/Hl7AnonymizerApp/Hl7AnonymizerApp.csproj -- --self-test sample.hl7
```

Example output:

```text
Valid=True Enc=UTF-8 HasPid=True PidCount=1 HasBinary=False BinCount=0 Entries=7 OrigLen=339 OutLen=341
```

## Used Software & Licenses

| Component | Version | License |
| --- | --- | --- |
| [.NET 10 Runtime & SDK](https://github.com/dotnet/runtime) | 10.0 | MIT |
| [Photino.NET](https://github.com/tryphotino/photino.NET) | 4.0.16 | Apache-2.0 |
| [HL7-V2](https://github.com/Efferent-Health/HL7-V2) | 3.8.0 | MIT |
| [Bogus](https://github.com/bchavez/Bogus) | 35.6.1 | MIT |

See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for full details on bundled libraries and Linux AppImage packaging dependencies.

## Releases & Update Check

- On Windows, the packaged `.exe` checks `https://github.com/basysdata-kb/hl7anonymizer/releases/latest/download/version.json` in the background (with a 4-second timeout; offline failures are silently ignored) and offers an in-app update button when a newer version is published.
- On Linux, automatic self-update is disabled; download the latest AppImage from GitHub Releases manually.
- Future CI/CD workflows can publish `Hl7AnonymizerApp.exe` (win-x64), `Hl7Anonymizer-x86_64.AppImage` (linux-x64), and a matching `version.json` (`{"version":"x.y.z","url":"..."}`) directly as GitHub Release assets.

## License

Copyright © 2026 Kurt Brauchli · [Basys Data](https://www.basysdata.ch)  
Licensed under the [MIT License](LICENSE).

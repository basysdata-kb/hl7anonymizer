# Third-Party Notices

HL7 Anonymizer incorporates or relies on the following open-source components:

## Application NuGet Dependencies

### .NET 10
- **Project**: https://github.com/dotnet/runtime
- **License**: MIT License
- **Copyright**: Copyright (c) .NET Foundation and Contributors

### Photino.NET (4.0.16)
- **Project**: https://github.com/tryphotino/photino.NET
- **License**: Apache License 2.0
- **Notice**: Includes native Photino (`Photino.Native`) wrappers for WebView2 (Windows) and WebKitGTK (Linux).

### HL7-V2 (3.8.0)
- **Project**: https://github.com/Efferent-Health/HL7-V2
- **License**: MIT License
- **Usage**: HL7 v2 message parsing (`Efferent.HL7.V2`).

### Bogus (35.6.1)
- **Project**: https://github.com/bchavez/Bogus
- **License**: MIT License
- **Usage**: Deterministic synthetic name, address, date, phone, and email generation.

## Test Dependencies

### xUnit (2.9.3), xunit.runner.visualstudio (3.0.2), Microsoft.NET.Test.Sdk (17.13.0)
- **Projects**: https://github.com/xunit/xunit, https://github.com/microsoft/vstest
- **Licenses**: Apache License 2.0 (xUnit) and MIT License (Microsoft.NET.Test.Sdk)

## Packaging & Runtime Dependencies (Linux AppImage)

### appimagetool (1.9.0)
- **Project**: https://github.com/AppImage/appimagetool
- **License**: MIT License
- **Usage**: Build-time packaging of the Linux x86_64 AppImage.

### System Libraries (Not Bundled)
On Linux, the AppImage dynamically links against host system libraries:
- **GTK 3** (`libgtk-3-0`) — LGPL-2.1+
- **WebKitGTK 4.1** (`libwebkit2gtk-4.1-0`) — LGPL-2.1+ / BSD
- **libnotify** (`libnotify4`) — LGPL-2.1+
- **glibc** — LGPL-2.1+

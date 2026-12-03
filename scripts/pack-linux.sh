#!/usr/bin/env bash
# Builds the Linux AppImage of HL7 Anonymizer (Photino + WebKitGTK, self-contained linux-x64) in Podman.
# Usage: ./scripts/pack-linux.sh [version] [output dir]
#   version     default: <Version> from src/Hl7AnonymizerApp/Hl7AnonymizerApp.csproj
#   output dir  default: ./dist-linux (gitignored)
# Result: <output dir>/Hl7Anonymizer-x86_64.AppImage
# Nothing is installed on the host; everything runs in throw-away containers.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
CSPROJ="$ROOT/src/Hl7AnonymizerApp/Hl7AnonymizerApp.csproj"
VERSION="${1:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$CSPROJ" | head -n1)}"
OUT="${2:-$ROOT/dist-linux}"
APPIMAGETOOL_URL="${APPIMAGETOOL_URL:-https://github.com/AppImage/appimagetool/releases/download/1.9.0/appimagetool-x86_64.AppImage}"

mkdir -p "$OUT"
OUT="$(cd "$OUT" && pwd)"

echo "Publishing linux-x64 + building the AppImage ($VERSION) in a .NET 10 container..."
podman run --rm -v "$ROOT:/src:ro" -v "$OUT:/out" -e VERSION="$VERSION" -e APPIMAGETOOL_URL="$APPIMAGETOOL_URL" \
  mcr.microsoft.com/dotnet/sdk:10.0 bash -c '
    set -euo pipefail
    # Clean copy of the sources (no bin/obj/previous outputs or .git from the host)
    mkdir -p /work
    tar -C /src \
      --exclude="./.git" \
      --exclude="./published" \
      --exclude="./dist-linux" \
      --exclude="./dist-win" \
      --exclude="*/bin" \
      --exclude="*/obj" \
      -cf - . | tar -C /work -xf -

    dotnet publish /work/src/Hl7AnonymizerApp/Hl7AnonymizerApp.csproj -c Release -r linux-x64 --self-contained true \
      -p:Version="$VERSION" -p:DebugType=none -o /tmp/pub
    find /tmp/pub -name "*.pdb" -delete
    test -f /tmp/pub/wwwroot/index.html

    # AppDir: app under usr/lib, AppRun, .desktop, icon
    APPDIR=/tmp/Hl7Anonymizer.AppDir
    mkdir -p "$APPDIR/usr/lib/hl7anonymizer" "$APPDIR/usr/share/icons/hicolor/256x256/apps"
    cp -r /tmp/pub/. "$APPDIR/usr/lib/hl7anonymizer/"
    chmod +x "$APPDIR/usr/lib/hl7anonymizer/Hl7AnonymizerApp"
    cp /work/src/Hl7AnonymizerApp/anonymizer.png "$APPDIR/hl7anonymizer.png"
    cp /work/src/Hl7AnonymizerApp/anonymizer.png "$APPDIR/usr/share/icons/hicolor/256x256/apps/hl7anonymizer.png"
    cat > "$APPDIR/AppRun" <<"RUN"
#!/bin/sh
HERE="$(dirname "$(readlink -f "$0")")"
exec "$HERE/usr/lib/hl7anonymizer/Hl7AnonymizerApp" "$@"
RUN
    chmod +x "$APPDIR/AppRun"
    cat > "$APPDIR/hl7anonymizer.desktop" <<DESK
[Desktop Entry]
Type=Application
Name=HL7 Anonymizer
Comment=Anonymize patient data in HL7 files
Exec=AppRun
Icon=hl7anonymizer
Categories=Utility;
Terminal=false
DESK

    # appimagetool is itself an AppImage: no FUSE in the container, so extract it
    mkdir -p /tmp/tool && cd /tmp/tool
    apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq file desktop-file-utils >/dev/null
    curl -fsSL -o appimagetool.AppImage "$APPIMAGETOOL_URL"
    chmod +x appimagetool.AppImage
    ./appimagetool.AppImage --appimage-extract >/dev/null
    ARCH=x86_64 ./squashfs-root/AppRun "$APPDIR" /out/Hl7Anonymizer-x86_64.AppImage
    chmod +x /out/Hl7Anonymizer-x86_64.AppImage
    ls -lh /out
  '

echo "Done -> $OUT/Hl7Anonymizer-x86_64.AppImage"

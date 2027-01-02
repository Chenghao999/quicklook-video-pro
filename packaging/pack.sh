#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
VERSION=$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' "$ROOT/packaging/QuickLook.Plugin.Metadata.config")
PROJ="$ROOT/src/QuickLook.Plugin.VideoPro/QuickLook.Plugin.VideoPro.csproj"; OUT="$ROOT/src/QuickLook.Plugin.VideoPro/bin/Release"; STAGE="$ROOT/artifacts/stage"; ART="$ROOT/artifacts"
rm -rf "$OUT" "$STAGE" && mkdir -p "$STAGE" "$ART"
dotnet build "$PROJ" -c Release -v q --no-incremental
(cd "$OUT" && find . -type f ! -name "*.pdb" ! -name ".DS_Store" -print0 | while IFS= read -r -d '' f; do mkdir -p "$STAGE/$(dirname "$f")"; cp "$f" "$STAGE/$f"; done)
cp "$ROOT/packaging/QuickLook.Plugin.Metadata.config" "$STAGE/QuickLook.Plugin.Metadata.config"; cp "$ROOT/LICENSE" "$STAGE/LICENSE"; cp "$ROOT/THIRD-PARTY-NOTICES.md" "$STAGE/THIRD-PARTY-NOTICES.md"
for f in QuickLook.Plugin.Metadata.config QuickLook.Plugin.VideoPro.dll MediaPreview.Core.dll QuickLookPro.Core.dll QuickLookPro.Geo.dll Translations.config LibVLCSharp.dll runtimes/win-x64/native/WebView2Loader.dll libvlc/win-x64/libvlc.dll viewer/index.html viewer/vendor/versions.json; do [ -f "$STAGE/$f" ] || { echo "ERROR: missing $f" >&2; exit 1; }; done
[ -f "$STAGE/QuickLook.Common.dll" ] && { echo "ERROR: QuickLook.Common.dll must not be shipped" >&2; exit 1; }
QL="$ART/QuickLook.Plugin.VideoPro-$VERSION.qlplugin"; rm -f "$QL"; (cd "$STAGE" && zip -q -r -X "$QL" . -x "*.DS_Store" -x "__MACOSX/*"); ZIP="${QL}"; ZIP="${ZIP%.qlplugin}.zip"; cp "$QL" "$ZIP"; ls -lh "$QL" "$ZIP"

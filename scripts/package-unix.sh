#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -ne 3 ]; then
  echo "Usage: $0 <rid> <publish_dir> <artifacts_dir>" >&2
  exit 2
fi

RID="$1"
PUBLISH_DIR="$2"
ARTIFACTS_DIR="$3"

if [ ! -d "$PUBLISH_DIR" ]; then
  echo "Publish directory not found: $PUBLISH_DIR" >&2
  exit 1
fi

mkdir -p "$ARTIFACTS_DIR"

# Ensure executable permissions on main binaries and any bundled native tools.
for bin in "$PUBLISH_DIR/ShaderRipper.App" "$PUBLISH_DIR/ShaderRipper.Cli"; do
  if [ -f "$bin" ]; then
    chmod +x "$bin"
  fi
done

if [ -d "$PUBLISH_DIR/tools/$RID" ]; then
  find "$PUBLISH_DIR/tools/$RID" -maxdepth 1 -type f -exec chmod +x {} +
fi

TAR_OUT="$ARTIFACTS_DIR/ShaderRipper-$RID.tar.gz"
rm -f "$TAR_OUT"
tar -C "$PUBLISH_DIR" -czf "$TAR_OUT" .
echo "Created $TAR_OUT ($(wc -c < "$TAR_OUT" | tr -d ' ') bytes)"

# Build an unsigned macOS .app bundle on osx-* RIDs.
case "$RID" in
  osx-arm64|osx-x64)
    APP_STAGE="$(mktemp -d)"
    trap 'rm -rf "$APP_STAGE"' EXIT
    APP_DIR="$APP_STAGE/ShaderRipper.app"
    MACOS_DIR="$APP_DIR/Contents/MacOS"
    RESOURCES_DIR="$APP_DIR/Contents/Resources"
    mkdir -p "$MACOS_DIR" "$RESOURCES_DIR"

    cp -a "$PUBLISH_DIR/." "$MACOS_DIR/"
    chmod +x "$MACOS_DIR/ShaderRipper.App"
    if [ -f "$MACOS_DIR/ShaderRipper.Cli" ]; then
      chmod +x "$MACOS_DIR/ShaderRipper.Cli"
    fi
    if [ -d "$MACOS_DIR/tools/$RID" ]; then
      find "$MACOS_DIR/tools/$RID" -maxdepth 1 -type f -exec chmod +x {} +
    fi

    cat > "$APP_DIR/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleDevelopmentRegion</key>
  <string>en</string>
  <key>CFBundleDisplayName</key>
  <string>ShaderRipper</string>
  <key>CFBundleExecutable</key>
  <string>ShaderRipper.App</string>
  <key>CFBundleIdentifier</key>
  <string>io.github.ningengit.shaderripper</string>
  <key>CFBundleInfoDictionaryVersion</key>
  <string>6.0</string>
  <key>CFBundleName</key>
  <string>ShaderRipper</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>0.1.0</string>
  <key>CFBundleVersion</key>
  <string>0.1.0</string>
  <key>LSMinimumSystemVersion</key>
  <string>12.0</string>
  <key>NSHighResolutionCapable</key>
  <true/>
</dict>
</plist>
PLIST

    APP_TAR_OUT="$ARTIFACTS_DIR/ShaderRipper-$RID-app.tar.gz"
    rm -f "$APP_TAR_OUT"
    tar -C "$APP_STAGE" -czf "$APP_TAR_OUT" "ShaderRipper.app"
    echo "Created $APP_TAR_OUT ($(wc -c < "$APP_TAR_OUT" | tr -d ' ') bytes)"
    ;;
esac

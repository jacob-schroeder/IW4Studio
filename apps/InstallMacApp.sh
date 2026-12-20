#!/bin/bash
set -eu
shopt -s extglob

output=$1
executable=$2
version=$3
resources="$(dirname "$0")/../Resources"
case "$executable" in
    "IW4 Studio")
        name="IW4 Studio"
        identifier=io.github.jacob-schroeder.iw4studio.local
        ;;
    IW4.Radiant.Desktop)
        name="IW4 Radiant"
        identifier=io.github.jacob-schroeder.iw4radiant.local
        ;;
    *) echo "Unknown desktop executable: $executable" >&2; exit 1 ;;
esac
if [[ -z "$output" || ! -x "$output/$executable" ]]; then
    echo "Missing desktop executable at $output/$executable" >&2
    exit 1
fi

applications=/Applications
if [[ ! -w "$applications" ]]; then
    applications="$HOME/Applications"
    mkdir -p "$applications"
fi
app="$applications/$name.app"
if [[ -e "$app" || -L "$app" ]]; then
    if [[ -L "$app" || ! -O "$app" || "$(plutil -extract CFBundleIdentifier raw "$app/Contents/Info.plist")" != "$identifier" ]]; then
        echo "warning: Skipping $app because it is not your local build." >&2
        exit 0
    fi
fi

stage=$(mktemp -d "$applications/.$name.XXXXXXXX")
cleanup() {
    if [[ -d "$stage/previous" && ! -e "$app" ]]; then
        mv "$stage/previous" "$app" || return 1
    fi
    rm -rf "$stage"
}
trap cleanup EXIT

contents="$stage/$name.app/Contents"
mkdir -p "$contents/MacOS" "$contents/Resources"
# Clone the build on APFS, excluding any separate dotnet publish output.
cp -cR "$output"/!(publish) "$contents/MacOS/"
if [[ "$executable" == "IW4 Studio" ]]; then
    # Studio writes preferences and recent files beside its executable.
    if [[ -f "$app/Contents/MacOS/appsettings.json" ]]; then
        cp "$app/Contents/MacOS/appsettings.json" "$contents/MacOS/"
    fi
    if [[ "$app/Contents/Resources/AppIcon.icns" -nt "$resources/logo.png" ]]; then
        cp "$app/Contents/Resources/AppIcon.icns" "$contents/Resources/"
    else
        icons="$stage/AppIcon.iconset"
        mkdir "$icons"
        for size in 16 32 128 256 512; do
            sips -z "$size" "$size" "$resources/logo.png" --out "$icons/icon_${size}x${size}.png" >/dev/null
            sips -z "$((2 * size))" "$((2 * size))" "$resources/logo.png" --out "$icons/icon_${size}x${size}@2x.png" >/dev/null
        done
        iconutil -c icns "$icons" -o "$contents/Resources/AppIcon.icns"
    fi
else
    cp "$resources/iw4radiant_logo.icns" "$contents/Resources/AppIcon.icns"
fi

cat > "$contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleExecutable</key><string>$executable</string>
    <key>CFBundleIdentifier</key><string>$identifier</string>
    <key>CFBundleName</key><string>$name</string>
    <key>CFBundleIconFile</key><string>AppIcon.icns</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleShortVersionString</key><string>$version</string>
    <key>CFBundleVersion</key><string>$version</string>
    <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST

if [[ -d "$app" ]]; then
    mv "$app" "$stage/previous"
fi
mv "$stage/$name.app" "$applications/"
echo "Installed $app"

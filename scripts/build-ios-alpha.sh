#!/usr/bin/env bash
set -euo pipefail

if [[ "$(uname -s)" != Darwin ]]; then
    echo "Run this script on a Mac with full Xcode installed." >&2
    exit 1
fi

cd "$(dirname "${BASH_SOURCE[0]}")/.."

xcode_version="$(xcodebuild -version 2>/dev/null | sed -n 's/^Xcode //p' || true)"
if [[ -z "$xcode_version" && -z "${DEVELOPER_DIR:-}" && -d /Applications/Xcode.app/Contents/Developer ]]; then
    export DEVELOPER_DIR=/Applications/Xcode.app/Contents/Developer
    xcode_version="$(xcodebuild -version 2>/dev/null | sed -n 's/^Xcode //p' || true)"
fi

case "$xcode_version" in
    27.2) sdk_version=10.0.404; workload_version=10.0.404 ;;
    26.6) sdk_version=10.0.302; workload_version=10.0.302.1 ;;
    *)
        echo "Install Xcode 27.2 or 26.6 and open it once. Detected: ${xcode_version:-no full Xcode}." >&2
        exit 1
        ;;
esac

if ! xcodebuild -checkFirstLaunchStatus; then
    echo "Open Xcode, accept the license, and let it finish installing its components." >&2
    exit 1
fi
if ! xcrun --sdk iphoneos --show-sdk-path >/dev/null; then
    echo "Install the iOS platform in Xcode Settings > Components." >&2
    exit 1
fi

export DOTNET_ROOT="$HOME/.noteriff-dotnet/$sdk_version"
export PATH="$DOTNET_ROOT:$PATH"
dotnet="$DOTNET_ROOT/dotnet"
if [[ ! -x "$dotnet" ]]; then
    installer="$(mktemp -t noteriff-dotnet)"
    trap 'rm -f -- "$installer"' EXIT
    curl --fail --silent --show-error --location https://dot.net/v1/dotnet-install.sh --output "$installer"
    bash "$installer" --version "$sdk_version" --install-dir "$DOTNET_ROOT" --no-path
fi

"$dotnet" workload install ios --version "$workload_version"

project=src/Noteriff.iOS/Noteriff.iOS.csproj
ipa_path="$PWD/src/Noteriff.iOS/bin/Noteriff-alpha.ipa"
"$dotnet" publish "$project" -c Release -r ios-arm64 \
    -p:EnableCodeSigning=false -p:CodesignRequireProvisioningProfile=false \
    -p:BuildIpa=true -p:IpaPackagePath="$ipa_path"

test -s "$ipa_path"
echo "Unsigned iPhone/iPad build: $ipa_path"

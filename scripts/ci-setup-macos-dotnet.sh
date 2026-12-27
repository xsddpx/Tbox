#!/usr/bin/env bash
# Some hosted macOS runners receive a truncated SDK from the builds CDN.
# Use the official dotnet blob origin and verify the release manifest digest.
set -euo pipefail
[[ "$(uname -s)" = Darwin && "$(uname -m)" = arm64 ]]
version="$(python3 -c 'import json;print(json.load(open("global.json"))["sdk"]["version"])')"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]
channel="${version%.*}"
root="$(mktemp -d "${RUNNER_TEMP:?}/tbox-sdk.XXXXXX")"
base=https://dotnetcli.blob.core.windows.net/dotnet
fetch() {
  curl --fail --silent --show-error --connect-timeout 15 --max-time 300 --retry 3 --retry-all-errors "$1" -o "$2"
}
fetch "$base/release-metadata/$channel/releases.json" "$root/releases.json"
sha="$(python3 - "$root/releases.json" "$version" <<'PY'
import json, re, sys
entries = {item['hash'] for release in json.load(open(sys.argv[1]))['releases']
           for sdk in release.get('sdks', []) if sdk['version'] == sys.argv[2]
           for item in sdk['files'] if item['rid'] == 'osx-arm64' and item['url'].endswith('.tar.gz')}
if len(entries) != 1 or not re.fullmatch('[0-9a-fA-F]{128}', next(iter(entries))):
    raise SystemExit('Missing or conflicting macOS ARM64 SDK hash')
print(entries.pop())
PY
)"
fetch "$base/Sdk/$version/dotnet-sdk-$version-osx-arm64.tar.gz" "$root/sdk.tar.gz"
printf '%s  %s\n' "$sha" "$root/sdk.tar.gz" | shasum -a 512 -c -
mkdir "$root/sdk"
tar -xzf "$root/sdk.tar.gz" -C "$root/sdk"
export DOTNET_ROOT="$root/sdk"
test "$("$DOTNET_ROOT/dotnet" --version)" = "$version"
echo "DOTNET_ROOT=$DOTNET_ROOT" >>"${GITHUB_ENV:?}"
echo "$DOTNET_ROOT" >>"${GITHUB_PATH:?}"

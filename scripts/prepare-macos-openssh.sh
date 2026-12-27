#!/usr/bin/env bash
# Build only the unprivileged, per-connection OpenSSH receiver and its helpers.
# Never install host keys, a launch daemon, or a system-wide sshd configuration.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"
[[ "$(uname -s)" == Darwin ]]
version=10.6p2
ssl=openssl-3.5.10
ssl_digest=809c73022dfbda5dc7c6c6908cb838d59cbbace61c02f4e6b5cbf0b3c456ca03
digest=9ae44872090cf2f06b3cf9ff147e7f16f309671340763ed2f99248398ae29d5b
archive="openssh-$version.tar.gz"
cache="$ROOT/TEMP/openssh"
runtime="$cache/runtime"
mkdir -p "$cache"
recipe="$(shasum -a 256 "$ROOT/scripts/prepare-macos-openssh.sh" | cut -d' ' -f1)-$(uname -m)"
if [[ -f "$runtime/recipe" && "$(cat "$runtime/recipe")" == "$recipe" ]] &&
   (cd "$runtime" && shasum -a 256 -c checksums >/dev/null); then exit 0; fi

stage="$(mktemp -d "$cache/build.XXXXXX")"
trap 'rm -rf "$stage"' EXIT
fetch() {
  local file="$1" checksum="$2" url="$3"
  if [[ ! -f "$cache/$file" ]]; then
    curl --retry 2 --fail --location --silent --show-error --proto '=https' --proto-redir '=https' \
      "$url" -o "$stage/$file"
    echo "$checksum  $stage/$file" | shasum -a 256 -c -
    mv "$stage/$file" "$cache/$file"
  fi
  echo "$checksum  $cache/$file" | shasum -a 256 -c -
  tar -xzf "$cache/$file" -C "$stage"
}
fetch "$archive" "$digest" "https://cdn.openbsd.org/pub/OpenBSD/OpenSSH/portable/$archive"
fetch "$ssl.tar.gz" "$ssl_digest" "https://github.com/openssl/openssl/releases/download/$ssl/$ssl.tar.gz"
export MACOSX_DEPLOYMENT_TARGET=26.0
cd "$stage/$ssl"
# Link libcrypto statically. Do not rely on a Homebrew installation on the user's Mac.
./Configure darwin64-arm64-cc no-shared no-tests no-module no-apps no-docs --openssldir=/etc/ssl >"$stage/openssl.log" 2>&1 ||
  { tail -30 "$stage/openssl.log" >&2; exit 1; }
make -j8 build_libs >>"$stage/openssl.log" 2>&1 ||
  { tail -30 "$stage/openssl.log" >&2; exit 1; }
cd "$stage/openssh-$version"
./configure --prefix=/usr --sysconfdir=/etc/ssh --with-ssl-dir="$stage/$ssl" --without-pam \
  --with-privsep-user=_sshd --with-privsep-path=/var/empty >"$stage/configure.log" 2>&1 ||
  { tail -30 "$stage/configure.log" >&2; exit 1; }
make -j4 sshd sshd-session sshd-auth >"$stage/make.log" 2>&1 || { grep -E "error:|Error " "$stage/make.log" | head -20 >&2; exit 1; }
mkdir -p "$runtime"
for binary in sshd sshd-session sshd-auth; do
  if otool -L "$binary" | tail -n +2 | grep -Evq '^[[:space:]]+(/usr/lib/|/System/Library/)'; then
    echo "Unexpected external dependency for $binary" >&2; exit 1
  fi
  install -m 755 "$binary" "$runtime/$binary"
done
install -m 644 LICENCE "$runtime/OpenSSH-LICENSE.txt"
install -m 644 "$stage/$ssl/LICENSE.txt" "$runtime/OpenSSL-LICENSE.txt"
cd "$runtime"
shasum -a 256 sshd sshd-auth sshd-session OpenSSH-LICENSE.txt OpenSSL-LICENSE.txt > checksums
printf '%s\n' "$recipe" > recipe

#!/usr/bin/env bash
# Builds the downloads of a release into dist/: one archive for each platform, and their checksums. It uploads nothing.
#
#   scripts/package.sh              linux-x64 and linux-arm64
#   scripts/package.sh linux-x64    only this one
set -euo pipefail
cd "$(dirname "$0")/.."

version="$(tr -d '[:space:]' < version.txt)"
platforms=("$@")
[ ${#platforms[@]} -gt 0 ] || platforms=(linux-x64 linux-arm64)

rm -rf dist
mkdir dist
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

for platform in "${platforms[@]}"; do
	name="fossegrim-$version-$platform"
	dotnet publish src/Fossegrim.Server -c Release -r "$platform" -p:DebugType=none -o "$work/publish-$platform"
	mkdir "$work/$name"
	install -m 755 "$work/publish-$platform/fossegrim-server" scripts/install.sh "$work/$name/"
	install -m 644 README.md INSTALL.md LICENSE LICENSE_COMPLETE NOTICE "$work/$name/"
	tar -C "$work" --owner=0 --group=0 --numeric-owner -czf "dist/$name.tar.gz" "$name"
done

(cd dist && sha256sum -- *.tar.gz > SHA256SUMS.txt)
ls -l dist

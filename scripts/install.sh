#!/usr/bin/env bash
# Installs Fossegrim from this folder as a systemd service, with the programs it needs if they are missing.
# Options go to fossegrim-server install-service, for example:
#
#   sudo ./install.sh --listen 0.0.0.0:8080
#
# Running it again updates the program. Settings, bots and playlists stay, and without options also those from before.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"

fail() { echo "$*" >&2; exit 1; }
has() { command -v "$1" > /dev/null; }

[ "$(id -u)" = 0 ] || fail "This installs a service, so it needs root: sudo ./install.sh"
has systemctl || fail "This needs a Linux with systemd."
[ -x "$here/fossegrim-server" ] || fail "fossegrim-server is missing next to this script. Use the download of a release."

packages() {
	if has apt-get; then
		apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq "$@"
	elif has dnf; then
		dnf install -y -q "$@"
	elif has pacman; then
		pacman -S --needed --noconfirm "$@"
	elif has zypper; then
		zypper --non-interactive install "$@"
	else
		fail "Install these first, then run this again: $*"
	fi
}

if ! has ffmpeg; then
	echo "Installing ffmpeg"
	packages ffmpeg
fi

# .NET uses it for HTTPS. Nearly every system has it already.
if ! { PATH="$PATH:/sbin:/usr/sbin" ldconfig -p 2> /dev/null || true; } | grep -q 'libssl\.so\.[13]'; then
	echo "Installing OpenSSL"
	packages openssl
fi

# yt-dlp runs the JavaScript of YouTube with it. It has to be outside of home directories, which the service cannot see.
if ! has deno; then
	case "$(uname -m)" in
		x86_64) target=x86_64-unknown-linux-gnu ;;
		aarch64) target=aarch64-unknown-linux-gnu ;;
		*) fail "There is no Deno for $(uname -m). Install Fossegrim without it: ./fossegrim-server install-service" ;;
	esac
	echo "Installing Deno into /usr/local/bin"
	missing=()
	has curl || missing+=(curl)
	has unzip || missing+=(unzip)
	[ ${#missing[@]} = 0 ] || packages "${missing[@]}"
	work="$(mktemp -d)"
	trap 'rm -rf "$work"' EXIT
	(
		cd "$work"
		file="deno-$target.zip"
		for name in "$file" "$file.sha256sum"; do
			curl -fsSL --proto '=https' -o "$name" "https://github.com/denoland/deno/releases/latest/download/$name"
		done
		sha256sum --check --quiet "$file.sha256sum"
		unzip -q "$file"
		install -m 755 deno /usr/local/bin/deno
	)
fi

"$here/fossegrim-server" install-service "$@"

# Installing Fossegrim

Fossegrim runs on Linux with systemd, on x64 and arm64. A small machine with 2 GB of memory is enough: the server needs about 200 MB while it plays. Each link it looks up takes about 440 MB more for some seconds, and there are never more than three at a time.

## Install

Download `fossegrim-<version>-linux-x64.tar.gz`, or `linux-arm64` for a Raspberry Pi and the like, and `SHA256SUMS.txt`. Then:

```bash
sha256sum --check --ignore-missing SHA256SUMS.txt
tar -xzf fossegrim-*-linux-x64.tar.gz
cd fossegrim-*-linux-x64
sudo ./install.sh
```

At the end it prints something like this:

```text
Fossegrim runs as a service now and starts with the system.
Web interface: http://musicbox:5480/
Name:          admin
Password:      xxxx-xxxx-xxxx-xxxx   It is shown only this once; change it in the settings.
```

Open the address, sign in, and enter the address of your TeamSpeak server, a name for the bot and its channel.

What the script does:

1. It installs **ffmpeg** with the package manager of the system, if it is missing. The bot needs it to play anything.
2. It installs **Deno** from its official release into `/usr/local/bin`, if it is missing. yt-dlp needs it for many videos.
3. It runs `fossegrim-server install-service`, which copies the program to `/opt/fossegrim`, creates the user `fossegrim` without any rights, writes `/etc/systemd/system/fossegrim.service`, and starts it.

**yt-dlp** needs no installation: the server downloads the official release itself and keeps it up to date.

If you would rather install ffmpeg and Deno yourself, run `sudo ./fossegrim-server install-service` instead of the script. The service cannot see home directories, so Deno has to be somewhere else.

## Options

They go to `install.sh` or to `install-service`:

| Option | |
| --- | --- |
| `--listen <address:port>` | Where the web interface can be reached. Default: port 5480 on all addresses. Only from the machine itself: `127.0.0.1:5480` |
| `--https` | HTTPS with a certificate that the server makes itself |
| `--certificate <file>`, `--certificate-key <file>` | HTTPS with this certificate, such as `fullchain.pem` and `privkey.pem` of certbot |
| `--data-dir <path>` | Where the server keeps everything. Default: `/var/lib/fossegrim` |

Running it again without options keeps the ones from before, so an update needs none. To change them, run it again with all the options you want: those you leave out go back to their defaults.

The firewall has to allow the port, for example with `sudo ufw allow 5480/tcp`.

## HTTPS and the internet

Without HTTPS the password and everything else goes through the network as it is. That is fine at home. Do not open the port to the internet like that.

**With a certificate of its own.** `sudo ./install.sh --https` is all it takes, and works without a domain. Nobody vouches for this certificate, so every browser warns once before it opens the page. Then forward a port of the router to port 5480 of the server.

**With a certificate for your domain.** No browser warns. The user `fossegrim` has to be able to read both files, so copy them to a folder for it:

```bash
sudo install -d -m 750 -g fossegrim /etc/fossegrim
sudo install -m 640 -g fossegrim fullchain.pem privkey.pem /etc/fossegrim/
sudo ./install.sh --listen 0.0.0.0:8443 --certificate /etc/fossegrim/fullchain.pem --certificate-key /etc/fossegrim/privkey.pem
```

(The user exists after the first installation.) A certificate of Let's Encrypt lasts three months at most. Have the two files copied again after each renewal, for example by a script in `/etc/letsencrypt/renewal-hooks/deploy/`. The server notices within a minute and needs no restart.

**With a reverse proxy.** It can get a certificate itself. Let the server listen on the machine itself only:

```bash
sudo ./install.sh --listen 127.0.0.1:5480
```

For example with [Caddy](https://caddyserver.com), which gets the certificate by itself:

```text
music.example.com {
	reverse_proxy 127.0.0.1:5480
}
```

The proxy has to run on the same machine and to send `X-Forwarded-For` and `X-Forwarded-Proto`, as Caddy does. Then wrong passwords count for each visitor, not for all together.

**With a VPN** such as WireGuard, nothing but the VPN is open to the internet.

After five failed attempts an address has to wait a minute, and when many addresses guess at the same time, all of them have to. A browser that has signed in before is not affected by that, so nobody can lock you out. The log names the address, for tools such as fail2ban: `Failed login from 203.0.113.5`. Choose a long password, or keep the random one.

## Every day

| | |
| --- | --- |
| See whether it runs | `systemctl status fossegrim` |
| Read the log | `journalctl -u fossegrim` |
| Restart it | `sudo systemctl restart fossegrim` |
| Set a new password | `sudo fossegrim-server set-password` |
| Set the password of the operator | `sudo fossegrim-server set-password --operator`, or in the settings |
| Update | Unpack the new download and run `sudo ./install.sh`. Options, settings and playlists stay |
| Back up | Stop the service and copy `/var/lib/fossegrim` |

The music goes on where it was after a restart.

## Coming from the original

The original Fossegrim 0.13 uses the same names and folders, so this version replaces it:

1. Stop it and make a copy, because there is no way back without it:

   ```bash
   sudo systemctl stop fossegrim
   sudo cp -a /var/lib/fossegrim /var/lib/fossegrim.before-1.0
   sudo cp -a /opt/fossegrim /opt/fossegrim.before-1.0
   ```

2. Run `sudo ./install.sh --listen 0.0.0.0:5480`, or with other [options](#options). It prints the password.

The bots keep their settings, their identity on the TeamSpeak server, their playlist and their history. The paired devices are gone, and the app no longer connects.

## When something does not work

- **The service does not start.** `journalctl -u fossegrim` says why, usually because another program has the port.
- **The web interface cannot be reached.** Check the firewall, and `--listen`.
- **A track is skipped: "The audio could not be read."** YouTube gave an address that does not work from your server. One cause is a server with a broken IPv6: the line `precedence ::ffff:0:0/96  100` in `/etc/gai.conf` makes it use IPv4 first. Restart the service after that.
- **"Nothing can be played right now, so I stopped."** Three tracks in a row did not play for a reason that is not theirs, such as YouTube turning the server away. The playlist stays as it is, and `!play` tries again.
- **Nothing can be found or played any more.** YouTube changes often. Look at the settings whether yt-dlp and Deno are there and not too old.

## Remove it

```bash
sudo systemctl disable --now fossegrim
sudo rm -r /etc/systemd/system/fossegrim.service /opt/fossegrim /usr/local/bin/fossegrim-server
sudo systemctl daemon-reload
sudo userdel fossegrim
sudo rm -r /var/lib/fossegrim /var/cache/fossegrim   # the bots, playlists and settings
```

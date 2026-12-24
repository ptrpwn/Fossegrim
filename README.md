# Fossegrim

> *In Norwegian folklore, the Fossegrim is a water spirit living beneath waterfalls who plays the fiddle so beautifully that trees dance – and who will play for anyone who asks.*

**A music bot for TeamSpeak that runs on a server.** It joins your channel, plays YouTube links and searches from the chat, and keeps a playlist. It runs as a systemd service and is set up in the browser; there is no app to install or to pair.

This is a changed version of [Fossegrim by CherryB3rry](https://github.com/CherryB3rry/Fossegrim), which has a desktop app instead of the web interface. [What is different](#what-is-different-from-the-original) is listed below.

## Install

On a Linux with systemd (x64 or arm64), with the download from the [releases](../../releases):

```bash
tar -xzf fossegrim-*-linux-x64.tar.gz
cd fossegrim-*-linux-x64
sudo ./install.sh
```

It installs ffmpeg and Deno if they are missing, starts the service, and prints the address of the web interface with the name and password to sign in. Open `http://<your server>:5480/`, sign in, and enter the address of your TeamSpeak server. [INSTALL.md](INSTALL.md) has the details: options, HTTPS, updates, and coming from the original.

## Commands in the TeamSpeak chat

Written into the channel of the bot, or to the bot as a private message.

| Command | What it does | Also |
| --- | --- | --- |
| `!play <link or words>` | Plays it now. The playlist goes on afterwards | `!p` |
| `!add <link or words>` | Adds it to the end of the playlist. A link to a YouTube playlist adds all its tracks | `!a` |
| `!playnext <link or words>` | Plays it after the current track | `!insert` |
| `!search <words>` | Shows what YouTube finds. Then `!play 2` or `!add 2` takes the second one | `!find` |
| `!next` | Plays the next track of the playlist. `!next 3` goes on by three tracks | `!skip`, `!n`, `!fwd` |
| `!ffwd` | Skips to the track after the next one, like `!next 2` | |
| `!previous` | Goes back to the track before | `!prev`, `!back` |
| `!pause`, `!resume` | Hold the track, and go on | `!unpause` |
| `!stop` | Ends the music and keeps the playlist. `!play` goes on | |
| `!playlist` | What plays and what comes next. `!playlist 2` shows the second page | `!queue`, `!list` |
| `!np` | What is playing, with its link | `!song` |
| `!this` | Only artist, title and link of what is playing | `!current` |
| `!status` | The connection, how long the bot has been running, what is playing, the next three tracks and more | |
| `!seek 1:30` | Goes to a position. `!seek +30` and `!seek -10` go on or back | |
| `!volume 40` | From 0 to 100. `!volume +10` and `!volume -10` change it | `!vol`, `!v` |
| `!repeat one` | Repeats this track. Also `!repeat all` and `!repeat off` | `!loop` |
| `!jump 3` | Plays number 3 of the playlist now | `!goto` |
| `!remove 3` | Takes number 3 out of the playlist | `!rm`, `!delete` |
| `!move 5 1` | Makes number 5 the first one | `!mv` |
| `!shuffle` | Puts the playlist into a random order | `!mix` |
| `!clear` | Empties the playlist. The current track plays on | |
| `!history` | What played before | |
| `!come`, `!home` | The bot comes into your channel (ask it in a private message), and goes back to its own | `!join`, `!leave` |
| `!help` | All commands in short. `!help play` tells more about one | `!commands` |

At first everyone in the channel of the bot may use all of them, and everyone on the server may call it with `!come`. The settings can limit that to chosen server groups and users; all others may then still add to the playlist, if you let them.

The bot writes as little as possible, in English or German. It answers questions such as `!np`, `!status` and `!playlist`, says which track a search found, and says when something did not work. Anything else that worked, it does not confirm: you hear it. If you would like to read every new track in the channel, turn that on in the settings.

A track that does not play is skipped. When three in a row do not play because of something else, for example because YouTube turns the server away, the bot stops, says why, and keeps the playlist. `!play` tries again.

## The same volume for every track

Before a track plays, the bot measures how loud it sounds as a whole and turns it up or down to the same loudness (-14 LUFS, as on YouTube and Spotify). Peaks stay below -1 dB, so nothing clips. The quiet and loud parts within a track stay as they are. The next track is measured while the current one plays; only a track that has to start at once takes a second or two longer. `!volume` sets how loud all of it is.

## The web interface

It shows what plays and what comes next, live. You can search, add, play, skip, go to a position, sort the playlist with the mouse or the keyboard, set the volume, and see what played before. The settings hold the bots, who may control them in chat, and the programs on the server. It works on a phone as well.

You sign in with a name and a password. There is a second account, `operator`, for others who may control the music but not see or change any settings. It is locked until you give it a password in the settings. To reach it from the internet, use HTTPS: see [INSTALL.md](INSTALL.md#https-and-the-internet).

## What is different from the original

- No desktop app, no pairing, no devices: the server has its own web interface.
- Linux with systemd only, as one program file.
- `!play` plays at once instead of adding to the queue; `!add` adds. New: `!playnext`, `!search`, `!previous`, `!jump`, `!move`, `!shuffle`, `!clear`, `!seek`, `!repeat`, `!history`, `!np` and the short forms.
- What played before is kept as part of the playlist, so that going back works, also after a restart.
- Every track plays at the same volume, and the bot writes far less in the chat.

Bots and settings of the original 0.13 are taken over.

## Build

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
git clone --recurse-submodules <address of this repository>
cd Fossegrim
dotnet test --solution Fossegrim.slnx
scripts/package.sh
```

`scripts/package.sh` writes the downloads for linux-x64 and linux-arm64 with their checksums to `dist/`. To try the server without installing it: `dotnet run --project src/Fossegrim.Server -- --data-dir /tmp/fossegrim --listen 127.0.0.1:5480`.

A release is a tag `vX.Y.Z` on `main` that matches `version.txt`, with its notes in `release-notes/X.Y.Z.md`. GitHub Actions then tests, builds and publishes it. Later changes to the notes on `main` are taken over as well.

## Credits and license

Fossegrim was made by [CherryB3rry and the Fossegrim contributors](https://github.com/CherryB3rry/Fossegrim), on the basis of [TS3AudioBot](https://github.com/Splamy/TS3AudioBot) by Splamy and its contributors. The Git history of both is in this repository.

It is licensed under the [Open Software License 3.0](LICENSE) (OSL-3.0), like both originals. [NOTICE](NOTICE) says what was changed, and [LICENSE_COMPLETE](LICENSE_COMPLETE) lists the third-party components with their licenses.

TeamSpeak is a registered trademark of TeamSpeak Systems GmbH. Fossegrim is not affiliated with or endorsed by TeamSpeak Systems.

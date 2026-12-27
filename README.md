<p align="center"><img src="docs/icon.png" width="96" alt=""></p>
<h1 align="center">MusicDeck</h1>
<p align="center"><b>Your music, and streams.</b></p>
<p align="center">
  <a href="https://github.com/athathin/MusicDeck/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/athathin/MusicDeck?label=release&color=7C5CFF"></a>
  <img alt="Windows 10 and 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-2B2F3A">
  <a href="LICENSE"><img alt="License" src="https://img.shields.io/github/license/athathin/MusicDeck?color=2B2F3A"></a>
</p>
<p align="center">
  <a href="https://github.com/athathin/MusicDeck/releases/latest/download/MusicDeck-win-x64.exe"><b>Download MusicDeck</b></a> ·
  <a href="https://github.com/athathin/MusicDeck/releases">All releases</a> ·
  <a href="#build-from-source">Build from source</a> ·
  <a href="https://github.com/athathin/AppDeck#the-deck-apps">The Deck apps</a>
</p>

![MusicDeck](docs/screenshots/songs.png)

MusicDeck plays the music in your own folder (songs, albums, playlists, lyrics) and can also play songs from YouTube, SoundCloud and Bandcamp without saving them. With MusicDeck for Android the same library, playlists and plays are on the phone too.

## Show, Don't Tell

| Feature | Preview |
| :-- | :-- |
| **Songs**<br>Every song in the music folder, sorted and searched (lyrics too), with favorites, the queue and the Now playing column. | <a href="docs/screenshots/songs.png"><img src="docs/screenshots/songs.png" width="460" alt="Songs"></a> |
| **Albums**<br>Albums with their covers and songs. | <a href="docs/screenshots/albums.png"><img src="docs/screenshots/albums.png" width="460" alt="Albums"></a> |
| **Stream**<br>Search YouTube, SoundCloud or Bandcamp, or paste a link, and play it straight away or add it to a playlist. | <a href="docs/screenshots/stream.png"><img src="docs/screenshots/stream.png" width="460" alt="Stream"></a> |
| **Statistics**<br>What you listened to on this PC and the phone: top songs, artists and hours. | <a href="docs/screenshots/statistics.png"><img src="docs/screenshots/statistics.png" width="460" alt="Statistics"></a> |
| **Settings and updates**<br>The music folder, the 10-band equalizer, and the Updates card. | <a href="docs/screenshots/settings.png"><img src="docs/screenshots/settings.png" width="460" alt="Settings and updates"></a> |

## Everything it does

- **Your own music**: songs, albums, artists, playlists (.m3u8), favorites, gapless playback, same loudness for every song.
- **Streaming** from YouTube, SoundCloud and Bandcamp, and Spotify playlists played from your own copies or YouTube.
- **Lyrics**, synced where the file has them, or looked up online if you allow it.
- **Smart playlists** with rules, a smarter shuffle, **radio** from a song, and a **sleep timer**.
- **Equalizer** (10 bands, presets), playback speed, **mini player** and taskbar buttons.
- **Tags**: edit them, find covers, **check tags** and **find duplicates**.
- **Your year** and **statistics**, counted on the PC and the phone.
- **Play on another device**: move the music between the PC and the phone mid-song on your home network; the controls on either one run the device that's playing.

## Downloads

- [**MusicDeck-win-x64.exe**](https://github.com/athathin/MusicDeck/releases/latest/download/MusicDeck-win-x64.exe): the latest version for 64-bit Windows 10 and 11.
  One file, nothing to install first (.NET is built in). Put it in a folder of its own and start it.
- [All releases and their notes](https://github.com/athathin/MusicDeck/releases).
- Windows may say it "protected your PC" the first time, because the file isn't signed: choose **More info › Run anyway**.

## Updates

MusicDeck keeps itself up to date from this page's releases (**Settings › System**, on by default): when it starts, and once a day while it waits in the tray, it installs the latest release. A new version that fails to start is swapped back for the one before. After an update the **release notes** show what changed, once (*Don't show again* turns that off; Settings shows them any time). [Report a bug, request a feature, or share a thought](https://github.com/athathin/MusicDeck/issues/new/choose).

## Build from source

With the [.NET 10 SDK](https://dotnet.microsoft.com/download):

```powershell
git clone https://github.com/athathin/MusicDeck
cd MusicDeck
dotnet publish MusicDeck/MusicDeck.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o out
```

Releases are built and signed on the developer's PC. The app only installs an update with that signature (`<file>.sig`, checked in `Signing.cs`), whoever put it on GitHub.

## The Deck apps

MusicDeck is one of the Deck apps: small Windows (and Android) apps that work offline, in the same look. [AppDeck](https://github.com/athathin/AppDeck) installs and updates all of them.

| | App | What it's for |
| :-: | :-- | :-- |
| <img src="https://raw.githubusercontent.com/athathin/AppDeck/main/docs/icon.png" width="32" alt=""> | [AppDeck](https://github.com/athathin/AppDeck) | One place for all the Deck apps: open, install, update and remove them, PC and phone. |
| <img src="https://raw.githubusercontent.com/athathin/BarDeck/main/docs/icon.png" width="32" alt=""> | [BarDeck](https://github.com/athathin/BarDeck) | A floating bar in place of the Windows 11 taskbar, with its own Start, search, Alt+Tab and quick settings. |
| <img src="https://raw.githubusercontent.com/athathin/ChatDeck/main/docs/icon.png" width="32" alt=""> | [ChatDeck](https://github.com/athathin/ChatDeck) | Offline AI chat on your own PC (Ollama), with a Code mode and a memory. |
| <img src="https://raw.githubusercontent.com/athathin/CleanDeck/main/docs/icon.png" width="32" alt=""> | [CleanDeck](https://github.com/athathin/CleanDeck) | Uninstaller that also removes the leftovers, with a backup of everything it removes. |
| <img src="https://raw.githubusercontent.com/athathin/DiskDeck/main/docs/icon.png" width="32" alt=""> | [DiskDeck](https://github.com/athathin/DiskDeck) | Shows what fills your drives as a map of blocks, with clean-up and duplicates. |
| <img src="https://raw.githubusercontent.com/athathin/FileDeck/main/docs/icon.png" width="32" alt=""> | [FileDeck](https://github.com/athathin/FileDeck) | File manager with tabs, two folders side by side, instant search, previews and fast copying. |
| <img src="https://raw.githubusercontent.com/athathin/GameDeck/main/GameDeck/Assets/icon.png" width="32" alt=""> | [GameDeck](https://github.com/athathin/GameDeck) · [for Android](https://github.com/athathin/GameDeck-Android) | Every PC game launcher in one library, with a controller-driven Big Picture mode. |
| <img src="https://raw.githubusercontent.com/athathin/MusicDeck/main/docs/icon.png" width="32" alt=""> | **MusicDeck** · [for Android](https://github.com/athathin/MusicDeck-Android) | Music player for your own files, plus streaming from YouTube, SoundCloud and Bandcamp. |
| <img src="https://raw.githubusercontent.com/athathin/NetDeck/main/docs/icon.png" width="32" alt=""> | [NetDeck](https://github.com/athathin/NetDeck) | The devices on your network, watched from the tray, with alerts, health and tools. |
| <img src="https://raw.githubusercontent.com/athathin/PackDeck/main/docs/icon.png" width="32" alt=""> | [PackDeck](https://github.com/athathin/PackDeck) | Archive tool on 7-Zip: open, extract and create .zip, .7z, .rar and more from the right-click menu. |
| <img src="https://raw.githubusercontent.com/athathin/PlanDeck/main/docs/icon.png" width="32" alt=""> | [PlanDeck](https://github.com/athathin/PlanDeck) · [for Android](https://github.com/athathin/PlanDeck-Android) | Notes, tasks, calendar and reminders, with desktop sticky notes and a phone app. |
| <img src="https://raw.githubusercontent.com/athathin/SenseDeck/main/docs/icon.png" width="32" alt=""> | [SenseDeck](https://github.com/athathin/SenseDeck) | Hardware monitor: temperatures, loads, fans, battery and drive health, with history and alerts. |
| <img src="https://raw.githubusercontent.com/athathin/SpecDeck/main/docs/icon.png" width="32" alt=""> | [SpecDeck](https://github.com/athathin/SpecDeck) | Everything that's in your PC, part by part, with upgrade advice and reports that are safe to share. |
| <img src="https://raw.githubusercontent.com/athathin/SyncDeck/main/docs/icon.png" width="32" alt=""> | [SyncDeck](https://github.com/athathin/SyncDeck) · [for Android](https://github.com/athathin/SyncDeck-Android) | Keeps folders in step between your PC and phone over Wi-Fi, plus phone notifications and calls on the PC. |
| <img src="https://raw.githubusercontent.com/athathin/TapDeck/main/docs/icon.png" width="32" alt=""> | [TapDeck](https://github.com/athathin/TapDeck) · [for Android](https://github.com/athathin/TapDeck-Android) | Turns your phone into a button panel for your PC: programs, games, keys and more, one tap each. |
| <img src="https://raw.githubusercontent.com/athathin/TidyDeck/main/docs/icon.png" width="32" alt=""> | [TidyDeck](https://github.com/athathin/TidyDeck) | Boxes on your desktop that keep its files and shortcuts in order. |

## License

[MIT](LICENSE). Copyright (c) 2026 athathin.

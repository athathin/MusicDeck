# Changelog

What changed in each version of MusicDeck. The newest version is always on the
[releases page](https://github.com/athathin/MusicDeck/releases/latest), and MusicDeck installs it by itself (Settings › System).

## 0.5.8 (27 Dec 2026)

New:
- Folders and "Show in folder" open in the program you use for folders, if that isn't File Explorer.

Fixed:
- A settings or data file that another program holds open for a moment no longer makes MusicDeck start empty, and a damaged one is kept as a copy.
- Songs on a drive without a Recycle Bin are no longer deleted for good without asking.
- A song that fails to open just after you moved on no longer stops the one that is playing.

## 0.5.7 (24 Dec 2026)

Security:
- Updates are only installed when they carry the developer's signature. A file that somebody else puts on MusicDeck's GitHub page is never
  installed; Settings › System then says so.

## 0.5.6 (23 Dec 2026)

New:
- Settings › System › Shortcuts: switches that put MusicDeck on the desktop and in the Start menu, or take it away again.

## 0.5.5 (22 Dec 2026)

Changed:
- MusicDeck rests while nothing plays: it uses about half the processor time it did with a paused song, and no longer saves its settings
  every 15 seconds when nothing changed.

## 0.5.4 (22 Dec 2026)

Fixed:
- Changing a playlist at the moment a download finished could lose one of the two changes: both now stay.
- A song saved on your other device could be missed until MusicDeck was restarted, when its list arrived through SyncDeck with an older
  time.

## 0.5.3 (22 Dec 2026)

Fixed:
- An update whose download stalls no longer keeps MusicDeck from opening: after 30 seconds without any data it gives up, MusicDeck starts
  as it is, and the update is tried again later.

## 0.5.2 (19 Dec 2026)

Fixed:
- The Settings window is now a normal window: it has its own taskbar button, other windows can go in front of it,
  and minimizing it sends it to the taskbar instead of a small bar at the bottom of the screen. It still opens
  over MusicDeck's window and closes with it.

## 0.5.1 (19 Dec 2026)

Fixed:
- Pausing, playing or jumping to another point of the song from the phone sometimes didn't stick, or showed the old
  state for a moment: each device now keeps showing what was asked for until the other one has done it, and the
  phone and the PC send "play" or "pause" instead of "play/pause", so they can't end up flipped.
- Pausing a song that's still starting now stops it instead of letting it start.

## 0.5.0 (19 Dec 2026)

Changed:
- **Play on another device**: the new devices button next to the volume moves the music between this PC
  and your phone mid-song (same queue, same song, same second). While it plays on the phone, the player bar, the
  mini player, the queue, the media keys and the tray run the phone, and a band under the bar says "Playing on <phone>".
  The phone app has the same button, so either one can take the music or control the other.
- This replaces the old phone link features (the phone's PC remote screen, Move the music, and Listen together).
  The phone needs MusicDeck for Android 0.3.0 or newer.

## 0.4.1 (19 Dec 2026)

Changed:
- Switching between Dark and Light in Settings changes the look at once, without a restart, and the music keeps playing.
- The heart (favourite) sits right after the song's title, in the player bar and in the Now playing column.
- Bigger arrows on the drop-down lists and on menus that open more choices.
- Better sound for saved songs: Download quality "Best" (the new default) saves YouTube's Opus audio as .opus,
  the best it offers for free. Streams already play at the best quality.
- Songs start sooner: the YouTube address of a song is looked up while you search and point at it, before you press play.
- Volume levelling aims at -14 LUFS (was -16), the usual level of music apps, so songs no longer sound quieter.
- A long title slides using far less processor (about a fifth of what it took), and not at all while MusicDeck is
  minimized or in the tray.

Fixed:
- Clicking an earlier line in the lyrics played from a few seconds before it, so the lyrics were out of step:
  jumping in a song now lands exactly where asked. The lyrics also stay still while the pointer is on them,
  so the line clicked is the one that plays.
- A song could stay on "loading" for minutes when YouTube held back its audio: if it hasn't started after 25 seconds,
  MusicDeck says so and plays the next song.
- A long title in the player bar sometimes had too little room (the room the previous song's title needed).

## 0.4.0 (13 Dec 2026)

New:
- Right-click the song playing (its title or cover in the player bar): Add to queue, Add to playlist, Start radio,
  Edit details, Trim start and end, Speed and pitch, Show in folder and the Sleep timer.
- Remove download: right-click a saved song (in Music\Downloads) › Remove download... sends it to the Recycle Bin,
  and playlists that had it play it from YouTube, SoundCloud or Bandcamp again. A song still waiting to download
  has Cancel download.

## 0.3.0 (13 Dec 2026)

New:
- A light theme. Settings › Appearance picks Dark, Light or Follow Windows; the new look comes with the next start
  (Restart now does it at once). The title bar and the tray menu follow it too.
- Settings are a window of their own, laid out like GameDeck's: sections on the left (General, Music folder, Sound, Playback, Phone and Streaming),
  then Appearance, System and Support, the same in every Deck app.
- Uninstall in Settings › System. With AppDeck installed it does it (and keeps its list right); without it, MusicDeck removes
  itself: its shortcuts and start-up entry go, and its folder (and, if you tick it, its data) go to the Recycle Bin.
- Settings › Support: Donate with PayPal, the GitHub page, and Report a problem.

## 0.2.1 (13 Dec 2026)

Bug fixes:
- Updates and release notes work even when GitHub's limit is reached. GitHub answers the Deck apps' questions only 60
  times an hour per PC, for all of them together; after that MusicDeck said "GitHub couldn't be reached" and the release notes
  couldn't be read. It now reads the newest version from GitHub's release page and the notes from the changelog, which
  have no such limit.
- No more build warnings from the tray menu code.

## 0.2.0 (13 Dec 2026)

New:
- **Recently played** has streamed songs too (YouTube, SoundCloud, Bandcamp, Spotify), and what you played on the
  phone: the last 50 different songs, newest first, from the play history both apps keep.

Bug fixes:
- Smart playlists' play counts could miss a play made right after another one.
- The tray menu's highlight sits evenly inside the menu (it leaned to one side), lined up with the separators.

## 0.1.1 (13 Dec 2026)

Bug fixes:
- The release notes window shows its ✕ (close) button properly again: it was cut down to a "›".

## 0.1.0 (13 Dec 2026)

The first release on GitHub. Version numbers start again from 0.1.0 here.

New:
- **Updates**: MusicDeck installs new versions from GitHub by itself, when it starts and once a day while it waits in
  the tray (Settings › Updates, on by default). Check now, any time, from the same card.
- **Release notes** after each update: what changed, as updates and bug fixes, with a link to report a bug, request a
  feature, or share a thought. Settings › Updates shows them again, or turns them off.

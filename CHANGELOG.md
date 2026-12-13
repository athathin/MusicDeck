# Changelog

What changed in each version of MusicDeck. The newest version is always on the
[releases page](https://github.com/athathin/MusicDeck/releases/latest), and MusicDeck installs it by itself (Settings › Updates).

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

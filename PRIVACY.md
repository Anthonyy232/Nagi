# Privacy Policy for Nagi

Nagi is a music player designed with speed, simplicity, and user privacy in mind. This document explains how Nagi handles your data and interacts with third-party services.

## Local-First Philosophy

Nagi is primarily a local music player. Your music library, playlists, and playback history are stored locally on your device. The app does not upload your library to a Nagi account or cloud library.

Nagi 3 uses a separate profile. Updating leaves earlier local data and saved credentials in place. Resetting data inside Nagi 3 applies only to its own profile. Use the account or server settings to revoke any earlier sessions you no longer need.

## Your Music Servers

If you add a Navidrome, other OpenSubsonic, or Jellyfin server, Nagi connects only to the address you enter. It reads the server's song list, playlists, album art, and lyrics, streams the songs you play, and sends back the songs you favorite or unfavorite and the songs you play, with the time you played them. Requests include Nagi's name and version, and Jellyfin also receives your PC's name, which it shows in its list of devices. Your local library is not sent to the server.

Nagi keeps the password or API key you sign in with in the Windows Credential Locker. For Jellyfin it keeps the access token the server issues instead of your password. Removing the server from Nagi deletes the saved sign-in and signs out of Jellyfin, which also takes Nagi off its list of devices.

## Third-Party Services (Opt-In)

Online metadata, online lyrics, scrobbling, and Discord Rich Presence are disabled by default. You can enable them in Settings. Application updates and optional romanization pack downloads are described separately below.

When you enable these services, Nagi sends the metadata needed for the request, such as artist names, album titles, track names, durations, and MusicBrainz IDs read from your tags, to the following providers:

### Metadata and Artwork
Nagi can fetch artist images, artist biographies, and album covers from the sources you leave enabled in Settings:
- **MusicBrainz**: To look up artist and album IDs that your tags don't include.
- **Wikipedia and Wikidata**: For artist biographies, requested in the app language.
- **Cover Art Archive**: For album covers of MusicBrainz releases.
- **Fanart.tv**: For artist images.
- **TheAudioDB**: For artist images and biographies.
- **Deezer**: For artist images and album covers.
- **Apple Music** (iTunes Search API): For album covers. Searches include your Windows region so they use your local catalog.

Album covers are looked up only for albums without local artwork, except when Discord Rich Presence is also enabled (see below).

### Lyrics
Nagi can fetch lyrics for your tracks from:
- **LrcLib**: A community-driven lyrics database.
- **NetEase Music**: For synchronized and plain text lyrics.

### Scrobbling and Social
- **Last.fm**: If you sign in through your browser, Nagi stores your Last.fm username and session key in your device's credential store. You can turn on scrobbling and Now Playing separately. Both send the artist, track title, album, track number and duration when available. Scrobbles also include the time playback started. Nagi queues eligible listens while offline and stops sending pending listens when you turn off scrobbling or disconnect.
- **ListenBrainz**: If enabled, Nagi sends listening history and, when separately enabled, the currently playing track to ListenBrainz or the compatible server you configure. Each listen includes the track name, artist, album, track number, duration, timestamp, the track's and release's MusicBrainz IDs when tagged, and Nagi's name and version. Requests use your user token to associate listening activity with your account.
- **Discord Rich Presence**: If enabled, Nagi will share your currently playing track details with your Discord client to display as your status. In Settings you can customize Details and State with the title, artist, album, year, genres, track number, disc number and album artist. Discord can only show images from the web, so when online metadata is also enabled and Discord is running, Nagi looks up the playing album's cover with the album cover sources above and shares that image link with Discord.

### Application Updates and Downloads
- **Updates**: Microsoft Store installations use the Store's update mechanism. Installations through the GitHub `.appinstaller` file use Windows App Installer to check GitHub for updates on launch. These update mechanisms are managed by Windows, rather than an in-app update setting.
- **Romanization packs**: Browsing available packs retrieves a catalog from GitHub. Installing a pack downloads its dictionaries. Romanization runs locally; Nagi does not upload lyric text for this processing.
- **Provider access**: Features that require a shared provider API key retrieve it from Nagi's API server. This request identifies the provider; it does not upload your music library.

## Data Usage

Online requests include the metadata needed for the feature and, for account-based services, authentication credentials. Remote services also receive connection information such as your IP address. Their handling of these requests is governed by their own privacy policies.

## Diagnostics

Nagi keeps up to seven log files on your device for troubleshooting. They can include file paths, track names, server addresses and error messages. Avoid posting these files publicly.

After a crash, Nagi can show a report with recent operations, error types, error codes and the methods involved. Nagi does not send this report automatically. Copying it puts it on the Windows clipboard. Review it before sharing it in a public GitHub issue.

## Changes to This Policy

We may update our Privacy Policy from time to time. We will notify you of any significant changes by updating the "Last Updated" date at the bottom of this document.

---
*Last Updated: January 1, 2027*

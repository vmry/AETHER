<p align="center"><img src="art/logo.png" width="70" alt="AETHER"></p>
<h1 align="center">AETHER</h1>
<p align="center"><strong>Every channel. One place.</strong></p>

[Deutsch](README.de.md) · [Getting started](docs/USER_GUIDE.md) · [FAQ](docs/user/FAQ.md) · [Discord](https://discord.gg/qPuH2tN6SN)

AETHER is a free, open-source IPTV player for Windows. Add your own authorised playlist or provider account to watch live TV, browse the guide and pick up a film or series where you left off. No channels, subscriptions or ads are bundled.

[**Download AETHER BETA 1.0 for Windows x64**](https://github.com/vmry/AETHER/releases/download/v1.0.0-beta.1/AETHER-1.0.0-beta.1-windows-x64.exe) · [Portable ZIP](https://github.com/vmry/AETHER/releases/download/v1.0.0-beta.1/AETHER-1.0.0-beta.1-windows-x64.zip) · [Checksums](https://github.com/vmry/AETHER/releases/download/v1.0.0-beta.1/SHA256SUMS.txt) · [Release notes](https://github.com/vmry/AETHER/releases/tag/v1.0.0-beta.1)

![Live TV and the channel list in AETHER](docs/screenshots/player.png)

## From the guide to the player

- Connect M3U or M3U8 playlists and Xtream Codes accounts. Add XMLTV listings, filter by category and find favourites with **Ctrl+K**.
- Pause live TV, return to the live edge, watch a programme from the archive or set a recording. Availability depends on your source.
- Watch up to four channels with MultiView, within your provider's connection limit. Switch sound between tiles or pop out the mini player.
- Choose audio and subtitles, change framing or go full screen. Press **I** for playback details and **Ctrl+S** to stop.

| Programme guide | Film library |
|---|---|
| ![Programme guide](docs/screenshots/guide.png) | ![Film library](docs/screenshots/movie.png) |

Screenshots use a local demonstration library with fictional listings. The interface supports English and German.

## Install

Use **Windows 10 22H2 or Windows 11 on x64** with Windows media components and a Direct3D 11 driver. Both editions include .NET and WinUI. Additional Windows codecs may be needed for some streams.

1. Choose the installer for a Start menu entry. For portable use, extract the full ZIP into a writable local folder and open `AETHER.exe`.
2. **This beta has no Authenticode publisher signature.** SmartScreen may show a warning. [Check SHA-256](docs/USER_GUIDE.md) before launching and keep Windows protection enabled.
3. Choose a file, playlist link or provider account. Prefer HTTPS. A provider can redirect to unencrypted HTTP, which can expose login details on the network.

Both editions check for updates automatically. AETHER verifies signed metadata and the downloaded package before installing on exit. Manage the channel in **Settings → Help → Version and updates**.

## AETHER ENGINE

[AETHER ENGINE](docs/development/ENGINE.md) handles streaming, buffering, track selection and playback in isolated media processes. It combines its own transport and codec code with Windows Media Foundation and Direct3D 11. Hardware decoding, HDR and audio output depend on the machine. See [tested formats and limits](docs/COMPATIBILITY.md).

## Support and development

For setup help, visit [Discussions](https://github.com/vmry/AETHER/discussions) or [Discord](https://discord.gg/qPuH2tN6SN). Use [Issues](https://github.com/vmry/AETHER/issues) for a reproducible bug or a feature request. Keep diagnostic archives private. [Privacy](docs/user/PRIVACY.md) · [Report a vulnerability](SECURITY.md)

To build, clone this repository on Windows, install the SDK in [global.json](global.json) and run the [locked restore, build and tests](docs/development/NATIVE_BUILD.md). See the [roadmap](docs/release/ROADMAP.md) and [contribution guide](CONTRIBUTING.md).

AETHER is licensed under [GPL-3.0-or-later](LICENSE). [Third-party notices](THIRD_PARTY_NOTICES.md) cover bundled components and data sources.

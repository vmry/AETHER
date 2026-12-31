<p align="center"><img src="art/logo.png" width="70" alt="AETHER"></p>
<h1 align="center">AETHER</h1>
<p align="center"><strong>Every channel. One place.</strong></p>

[English](README.md) · [Erste Schritte](docs/USER_GUIDE.md#erste-schritte) · [FAQ](docs/user/FAQ.md#deutsch) · [Discord](https://discord.gg/qPuH2tN6SN)

AETHER ist ein kostenloser, quelloffener IPTV-Player für Windows. Verbinde deine eigene autorisierte Senderliste oder dein Anbieterkonto. Sieh live fern, stöbere im Programm und setze Filme oder Serien an der letzten Stelle fort. AETHER enthält keine Sender, Abonnements oder Werbung.

[**AETHER BETA 1.0 für Windows x64 herunterladen**](https://github.com/vmry/AETHER/releases/download/v1.0.0-beta.1/AETHER-1.0.0-beta.1-windows-x64.exe) · [Portable ZIP](https://github.com/vmry/AETHER/releases/download/v1.0.0-beta.1/AETHER-1.0.0-beta.1-windows-x64.zip) · [Prüfsummen](https://github.com/vmry/AETHER/releases/download/v1.0.0-beta.1/SHA256SUMS.txt) · [Versionshinweise](https://github.com/vmry/AETHER/releases/tag/v1.0.0-beta.1)

![Live-TV mit Senderliste in AETHER](docs/screenshots/player.png)

## Vom Programm zur Wiedergabe

- Füge M3U- oder M3U8-Listen und Xtream-Codes-Konten hinzu. Übernimm XMLTV-Programmdaten, filtere nach Kategorien und finde Favoriten mit **Strg+K**.
- Pausiere Live-TV, springe zum Live-Bild, öffne Sendungen aus dem Archiv oder plane Aufnahmen. Das Angebot hängt von der Quelle ab.
- Zeige mit MultiView bis zu vier Sender innerhalb deines Verbindungslimits an. Wechsle den Ton zwischen den Kacheln oder öffne den Mini-Player.
- Wähle Ton und Untertitel, ändere das Bildformat oder wechsle ins Vollbild. **I** zeigt die Wiedergabedaten. **Strg+S** beendet die Wiedergabe.

| Programm | Filme |
|---|---|
| ![Programmübersicht](docs/screenshots/guide.png) | ![Filmbibliothek](docs/screenshots/movie.png) |

Die Aufnahmen zeigen eine lokale Beispielbibliothek mit erfundenen Sendungen. Die Oberfläche unterstützt Deutsch und Englisch.

## Installation

Du benötigst **Windows 10 22H2 oder Windows 11 auf einem x64-PC**, Windows-Medienkomponenten und einen Direct3D-11-Treiber. .NET und WinUI sind enthalten. Einige Sender benötigen zusätzliche Windows-Codecs.

1. Das Setup erstellt einen Startmenüeintrag. Für die portable Verwendung entpackst du die gesamte ZIP in einen beschreibbaren lokalen Ordner und öffnest `AETHER.exe`.
2. **Diese Beta hat keine Authenticode-Herausgebersignatur.** SmartScreen kann eine Warnung anzeigen. [Prüfe den SHA-256-Wert](docs/USER_GUIDE.md#erste-schritte) vor dem Start und lass die Windows-Schutzfunktionen eingeschaltet.
3. Wähle eine Datei, einen Playlist-Link oder ein Anbieterkonto. Bevorzuge HTTPS. Bei Weiterleitungen auf unverschlüsseltes HTTP können Dritte im Netzwerk deine Anmeldedaten mitlesen.

Beide Ausgaben suchen automatisch nach Updates. AETHER prüft die signierten Metadaten und das Paket vor der Installation beim Beenden. Den Kanal verwaltest du unter **Einstellungen → Hilfe → Version und Updates**.

## AETHER ENGINE

Die [AETHER ENGINE](docs/development/ENGINE.md) verarbeitet Streams, Puffer, Spuren und Wiedergabe in isolierten Medienprozessen. Sie verbindet eigene Transport- und Codec-Komponenten mit Windows Media Foundation und Direct3D 11. Hardwaredekodierung, HDR und Tonausgabe hängen vom Gerät ab. [Geprüfte Formate und Einschränkungen](docs/COMPATIBILITY.md)

## Hilfe und Entwicklung

Fragen zur Einrichtung sind in [Discussions](https://github.com/vmry/AETHER/discussions) oder auf [Discord](https://discord.gg/qPuH2tN6SN) willkommen. Melde reproduzierbare Fehler und Wünsche in [Issues](https://github.com/vmry/AETHER/issues). Halte Diagnosearchive privat. [Datenschutz](docs/user/PRIVACY.md#deutsch) · [Sicherheitsproblem melden](SECURITY.md#deutsch)

Klone das Repository unter Windows, installiere das SDK aus [global.json](global.json) und folge der [Bauanleitung mit Tests](docs/development/NATIVE_BUILD.md). [Roadmap](docs/release/ROADMAP.md#deutsch) · [Mitwirken](CONTRIBUTING.md)

AETHER steht unter der [GPL-3.0-or-later](LICENSE). Die [Drittanbieterhinweise](THIRD_PARTY_NOTICES.md) nennen die mitgelieferten Komponenten und Datenquellen.

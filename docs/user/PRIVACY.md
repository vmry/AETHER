# Privacy in AETHER

[Deutsch](#deutsch)

## What stays on the PC

The installed edition keeps its profile in `%LOCALAPPDATA%\AETHER-Desktop\Profile`. Portable copies use `Profile` beside `AETHER.exe`. Recording files are stored in the chosen output folder.

AETHER encrypts saved source details with a key protected by Windows for the current user. This protection does not cover every library field or recording. A portable copy can still contain personal information, and moving it to another Windows account can make saved credentials unreadable. Keep profiles and recording folders private.

Profile backups can expose titles, viewing history and timer information. The integrity check is linked to your Windows account. Restoring a profile saves a safety copy in the current profile folder. Backups and recorded videos survive uninstallation. Remove them separately if you no longer want to retain them.

## What connects to the network

- Your sources, their delivery servers and guide providers receive requests for playback, listings and library information. Artwork can come from additional hosts. They can see your IP address and details of the requested content.
- Use HTTPS where available. A provider can redirect playback to HTTP without asking. Unencrypted requests can reveal credentials and media to others on the network. Only allow local network access for sources you trust.
- Automatic checks at launch and every six hours contact GitHub and its download hosts for release metadata and packages. These services see connection information such as your IP address. Disable checks in Settings → Help → Version and updates.
- Diagnostics are local. Extended tracing is opt-in. Reports may identify hardware and the timing of events. Review every field and your own description before exporting. Use encrypted export and send the key separately. No telemetry, automatic upload, screenshots or memory dumps.
- Opening a GitHub or Discord link takes you to that service. Keep credentials, playlist addresses, personal paths and raw logs out of posts.

## Deutsch

Die installierte Ausgabe speichert das Profil in `%LOCALAPPDATA%\AETHER-Desktop\Profile`. Die portable Ausgabe nutzt `Profile` neben `AETHER.exe`. Aufnahmen liegen im gewählten Zielordner.

Gespeicherte Quellen sind verschlüsselt. Windows schützt den Schlüssel für dein Benutzerkonto. Der Schutz erstreckt sich nicht auf alle Bibliotheksdaten und Aufnahmen. Behandle auch die portable Ausgabe vertraulich. In einem anderen Windows-Konto lassen sich die gespeicherten Zugangsdaten möglicherweise nicht mehr lesen.

Bei Wiedergabe und Aktualisierung sehen Anbieter, Auslieferungsserver und Programmquellen deine IP-Adresse und die angefragten Inhalte. Cover können von weiteren Servern kommen. Bevorzuge HTTPS. Bei einer automatischen Weiterleitung auf HTTP können andere im Netzwerk Zugangsdaten und Medien mitlesen. Erlaube den Zugriff aufs lokale Netzwerk nur für vertrauenswürdige Quellen.

Beim Start und alle sechs Stunden prüft AETHER über GitHub und dessen Downloadserver auf neue Veröffentlichungen. Dabei sehen diese Dienste Verbindungsdaten wie deine IP-Adresse. Die Prüfung lässt sich unter Einstellungen → Hilfe → Version und Updates abschalten.

Die Diagnose bleibt lokal. Erweiterte Aufzeichnungen startest du selbst. Berichte können Geräte und Zeitpunkte erkennen lassen. Prüfe alle Angaben samt Beschreibung vor dem Export. Nutze den verschlüsselten Export und übermittle den Schlüssel getrennt. Keine Telemetrie, automatischen Uploads, Bildschirmfotos oder Speicherabbilder.

Links zu GitHub und Discord öffnen externe Dienste. Veröffentliche dort keine Zugangsdaten, Playlist-Adressen, persönlichen Dateipfade oder ungeprüften Protokolle.

Profilsicherungen können Titel, Verlauf und Aufnahmezeiten offenlegen. Die Integritätsprüfung ist an dein Windows-Konto gebunden. Beim Wiederherstellen legt AETHER im Profilordner eine Sicherung des bisherigen Profils an. Sicherungen und Aufnahmevideos bleiben bei der Deinstallation erhalten. Lösche sie separat, wenn du sie nicht mehr brauchst.

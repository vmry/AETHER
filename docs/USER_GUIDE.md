# Getting started

[Erste Schritte auf Deutsch](#erste-schritte) · [FAQ](user/FAQ.md)

## Choose a copy

Use the **installer** for a regular Windows account. Choose the **portable ZIP** for an independent folder. Extract everything to a local folder you can write to, keep `portable.flag` in place and launch `AETHER.exe`. The app needs Windows 10 22H2 or Windows 11 on x64.

AETHER BETA 1.0 has no Authenticode publisher signature. SmartScreen may show a warning. Compare the entire SHA-256 value with the entry for your file in [SHA256SUMS.txt](https://github.com/vmry/AETHER/releases/download/v1.0.0-beta.1/SHA256SUMS.txt). Open PowerShell in your download folder and run the matching line.

```powershell
Get-FileHash .\AETHER-1.0.0-beta.1-windows-x64.exe -Algorithm SHA256
Get-FileHash .\AETHER-1.0.0-beta.1-windows-x64.zip -Algorithm SHA256
```

If the values differ or the origin is uncertain, stop. A matching checksum confirms file integrity relative to that list. Keep Windows security features enabled.

## Connect a source

1. **M3U file** opens a local playlist. **M3U link** takes a playlist address. **Xtream Codes** uses a server address, username and password from your provider. Prefer HTTPS. A redirect to HTTP may expose login or viewing data.
2. Keep **Load TV listings automatically** on. If your source has no listings, expand **Custom TV guide** for an XMLTV file or link. You can also add it later.
3. Choose **Connect source**. In Live TV, select **Categories**, choose a group and open a channel. Switching groups leaves the current stream playing.

To open a local video without a subscription, press **Ctrl+O**.

## Find your way around

| I want to… | Use |
| --- | --- |
| Find a channel from anywhere | **Search** or Ctrl+K |
| Change live categories | **Categories** or Ctrl+G |
| Open the channel list | L. Use the pin to dock it. |
| Return from the guide or library | **Return to player** or Ctrl+Enter |
| Continue a series | **Continue watching**. Check the episode before resuming. |
| Go back to the live edge | End |
| See what is actually playing | **Playback info** or I |
| Toggle full screen or mini-player | F11 or P |
| Adjust language or reduce motion | **Settings → General → Language and controls** |
| Find the FAQ | F1 |

For a scheduled recording, choose an upcoming show in the guide. Keep AETHER open and the PC awake. Check the output folder, available disk space and stream allowance before leaving it unattended. Times are local to the PC.

## Control playback

**Space** pauses or resumes. **Stop** or **Ctrl+S** closes playback, including additional MultiView pictures. **F11** exits full screen without stopping. Move the pointer off the controls and wait briefly to hide them.

Use **Audio & subtitles** to choose audio, then **Choose subtitles** for primary, secondary or external text. **…** has picture size, playback information and advanced options. During live TV it also contains **Up next**, recordings and MultiView. Active recordings continue to use a stream after playback stops. Use the red recording button to stop the instant recording separately.

**Alt+Left**, the mouse back button or **Esc** returns to the previous settings page. Esc clears an active settings search first. **Overview** shows every category. Close the panel with **×** to revisit the same category later.

## Back up a library

In your own library open **Settings → Backup and restore**. Stop playback and finish recordings first. A full profile (.trbackup) includes library data, saved sources and timers. Use .trconfig for preferences only. Store both privately and restore on the same PC under the same Windows account. Recording videos are separate. After a successful import, reopen AETHER. Review scheduled recordings before playing.

## Updates

Under **Settings → Help → Version and updates**, check manually or leave automatic checks enabled. Official copies check at launch and every six hours, verify signed packages and offer installation on exit. Finish recordings before closing. If setup is interrupted, close AETHER and run the verified installer in the same folder.

## Erste Schritte

[Häufige Fragen](user/FAQ.md#deutsch) · [Datenschutz](user/PRIVACY.md#deutsch)

Für Windows 10 22H2 oder Windows 11 auf einem x64-PC. Das Setup installiert AETHER für dein Windows-Konto. Die portable Ausgabe entpackst du vollständig in einen beschreibbaren Ordner. Lass `portable.flag` dort und starte `AETHER.exe`.

AETHER BETA 1.0 hat keine Authenticode-Herausgebersignatur. SmartScreen kann eine Warnung anzeigen. Nutze den passenden PowerShell-Befehl oben im Download-Ordner und vergleiche den ganzen Wert mit der lokalen SHA256SUMS.txt. Bei einer Abweichung oder unklarer Herkunft die Datei nicht öffnen. Lass die Windows-Schutzfunktionen eingeschaltet.

1. Wähle **M3U-Datei** für eine lokale Liste, **M3U-Link** für eine Adresse oder **Xtream Codes** für ein Anbieterkonto. Bevorzuge HTTPS. Bei einer Weiterleitung zu HTTP können Dritte im Netzwerk deine Daten mitlesen.
2. Lass **Programmdaten automatisch laden** eingeschaltet. Fehlen die Daten, öffne **Eigene Programmquelle** für eine XMLTV-Datei oder einen Link.
3. Wähle **Quelle verbinden**. Öffne im Live-TV **Kategorien**, wähle eine Gruppe und dann einen Sender. Beim Wechsel der Kategorie läuft der bisherige Sender weiter.

Mit **Strg+O** kannst du direkt eine lokale Videodatei öffnen. Strg+K öffnet die Suche, Strg+G die Kategorien und L die Senderliste. Mit der Stecknadel dockst du die Liste an. Strg+Eingabe führt zurück zur Wiedergabe. Ende springt zum Live-Bild. I zeigt die Wiedergabeinfo, F11 schaltet das Vollbild um und P den Mini-Player.

**Leertaste** pausiert oder setzt fort. **Beenden** oder **Strg+S** schließt die Wiedergabe einschließlich weiterer MultiView-Bilder. **F11** verlässt das Vollbild. Zum Ausblenden der Leiste bewege den Zeiger aus der Leiste und warte kurz.

Unter **Ton & Untertitel** wählst du die Tonspur und öffnest die Untertitelauswahl. Unter **…** findest du Bildformat, Wiedergabedaten und weitere Optionen. Bei Live-TV kommen Programmvorschau, Aufnahme und MultiView hinzu. Laufende Aufnahmen belegen nach dem Stopp weiterhin eine Verbindung. Über das rote Aufnahmesymbol beendest du den Sofortmitschnitt separat.

**Alt+Links**, die Zurück-Taste der Maus oder **Esc** führen zur vorherigen Einstellungsseite. Esc leert zuerst eine aktive Einstellungssuche. **Übersicht** zeigt alle Kategorien. Schließe das Menü mit **×**, um die Kategorie beim nächsten Öffnen wiederzusehen.

Unter **Weiterschauen** siehst du die zuletzt angespielte Folge. Für eine Aufnahme wähle eine künftige Sendung im Programm. Prüfe Speicherplatz und Verbindungslimit. AETHER muss geöffnet und der PC wach bleiben. Die Planung nutzt die Ortszeit des PCs.

Unter **Einstellungen → Allgemein → Sprache und Bedienung** kannst du die Bewegung reduzieren. F1 öffnet die Hilfe.

Unter **Einstellungen → Hilfe → Version und Updates** kannst du manuell suchen oder die automatische Suche aktiviert lassen. Offizielle Ausgaben prüfen beim Start und alle sechs Stunden auf Updates. Sie prüfen die Signaturen und bieten die Installation beim Beenden an. Beende vorher alle Aufnahmen. Bei einem abgebrochenen Setup schließe AETHER und starte die geprüfte Installationsdatei im selben Ordner erneut.

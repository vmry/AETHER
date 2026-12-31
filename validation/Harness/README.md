# AETHER Engine Host

Minimaler Integrationstest unter Windows x64 mit .NET 10 SDK und H.264-Decoder. Kein WinUI, keine zusätzlichen Player, kein Netzwerkzugriff beim Test. Den Aufruf aus dem Quellverzeichnis in einer interaktiven Windows-Sitzung ausführen.

```powershell
dotnet run -c Release --project validation/Harness/EngineHost.csproj -- "D:\AETHER-Phase-22\Pruefmedien"
```

Als einziges Argument das lokale Verzeichnis mit dem Unterordner `MKV` aus dem unveränderten Prüfpaket angeben. Der Host überprüft die SHA-256-Werte der drei tonlosen Clips vor dem Abspielen. Den generierten Windows-Apphost verwenden (`dotnet run` startet ihn), da jeder Medienprozess dieselbe EXE mit internem Startargument ausführt.

- `AETHER.Engine` liest die Matroska-Zeitstempel. Geprüft werden 192 Bilder mit 24000/1001 fps, 200 mit 25 fps und 300 mit variablen 25–50 fps, außerdem Generationen, Suchgrenzen und die gemeinsame Untertitelzeitachse.
- Der Test erzeugt temporär SRT, WebVTT, ASS, SSA und eine kleine PGS-Bitmap mit geteilter Nutzlast, Palette und Löschzeit. Er prüft die dekodierten Pixel, Zeitgrenzen, Doppelauswahl, Versatz und Aus.
- `Sessions.StartAsync` startet je Clip den isolierten Windows-Decoder. Ein unsichtbares natives Fenster dient als Ausgabeziel. Der Host kontrolliert Bildfortschritt und gemeldete Bildraten. Beim zweiten Clip werden Pause, Sprung, externe Untertitel, beide Textspuren, Wechsel zur Bitmap und das Abschalten beider Spuren zusätzlich über den Prozesskanal geprüft.

Der Rückgabewert ist 0 bei Erfolg, 1 bei einem Fehler während der Prüfung und 2 bei fehlendem Medienverzeichnis. Die Konsolenausgabe zeigt jeden geprüften Schritt. Die Prüfung deckt den Zustand bis zum Medienprozess ab. Darstellung und Lesbarkeit der eingeblendeten Untertitel prüft man separat in AETHER.

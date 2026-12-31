# AETHER BETA 1.0 · Windows components

The original AETHER and AETHER.Engine code is provided under GPL-3.0-or-later.
The [project license](../LICENSE) applies to that code. Third-party components
retain their respective terms.

| Component | Origin and terms |
| --- | --- |
| .NET runtime and ProtectedData 10.0.16 | [.NET MIT license](../licenses/dotnet.txt), [third-party notices](../licenses/dotnet-third-party.txt) |
| Microsoft.Data.Sqlite.Core 10.0.16 | [MIT](../licenses/efcore.txt) |
| SQLitePCLRaw.core and SQLitePCLRaw.provider.winsqlite3 3.0.5 | SourceGear, LLC, [Apache-2.0](../licenses/apache-2.0.txt) |
| Windows App SDK 1.8.260921001, WinUI, Windows ML, WebView2 and supporting packages | [Package-specific notices](../WinUILicenses/README.md), [Windows App SDK terms](https://www.nuget.org/packages/Microsoft.WindowsAppSDK/1.8.260921001/License) |
| Microsoft.Windows.SDK.NET.Ref 10.0.19041.57 | Microsoft.Windows.SDK.NET.dll and WinRT.Runtime.dll from lib/net8.0, [Windows SDK terms](https://aka.ms/WinSDKLicenseURL), [redistribution list](https://learn.microsoft.com/en-us/legal/windows-sdk/redist) |
| Windows-supplied components | Media Foundation, Direct3D and winsqlite3 belong to Windows. Decoder and audio device availability depends on the system. |

The [bill of materials](../SBOM.cdx.json) covers the bundled package and
identifies the operating system as an external dependency. AETHER uses system APIs to
access available decoders. Optional codec packages and device drivers are
outside this distribution. The separate installer uses [Inno Setup](../licenses/innosetup.txt).

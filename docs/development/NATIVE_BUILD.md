# Build AETHER for Windows x64

Use Windows x64 with the media components, Git, PowerShell 7.4 or newer and the .NET SDK in [global.json](../../global.json). Run from the repository root. Start in a new directory. No media SDK, visual designer, secret or private submodule is required. Expect a first restore from NuGet.

```powershell
git clone https://github.com/vmry/AETHER.git
Set-Location AETHER
dotnet restore winui/AETHER.WinUI.csproj -p:Platform=x64 -m:1 --locked-mode
dotnet build winui/AETHER.WinUI.csproj -c Release -p:Platform=x64 -m:1 --no-restore
dotnet restore tests/AETHER.Tests.csproj -p:Platform=x64 -m:1 --locked-mode
dotnet build tests/AETHER.Tests.csproj -c Release -p:Platform=x64 -m:1 --no-restore
$tests = (Get-ChildItem tests/bin -Recurse -Filter AETHER.Tests.dll | Select-Object -First 1).FullName
dotnet $tests
dotnet $tests --engine
```

For a source archive, extract it and start at the first restore command. Run the application from the WinUI output folder. Ordinary debug and source builds cannot receive official updates. Use separate test profiles.

## Rebuild installation packages

For the additional release checks, use a **clean Git checkout with full history** and a current MSYS2 x86_64-w64-mingw32 GCC on PATH. The launcher links only Windows system libraries. The following commands obtain the hash-pinned Inno Setup 7.1.1 tool from NuGet and reuse the packages restored above.

```powershell
./build/Preflight.ps1 -Full
$inno = ./build/Inno.ps1 -Directory ../aether-inno
$compiler = (Get-Command gcc.exe -CommandType Application | Select-Object -First 1).Source
./build/Build-Release.ps1 -Compiler $inno -RecoveryCompiler $compiler -Destination ../aether-output
```

Use a new empty destination outside the checkout. The script compiles the WinUI app and recovery launcher, checks the payload against the reviewed file list, and writes the installer, ZIP, CycloneDX SBOM and hashes. The local one-use inventory key and installer metadata mean that separate builds have different digests. The inventory key cannot authorise an update. A signed release manifest identifies the exact distributed archive. CI has no production signing authority.

## Optional media tests

Use `--codec <fixture-directory>` or `--playback24 <fixture-directory> <reference.mov>` on the test executable only with the matching synthetic fixtures. For `--flac-movie <short.mp4> <reference.s32le>`, use a non-fragmented AVC movie with embedded FLAC and independently decoded interleaved PCM in the original sample rate and channel order. Test videos, references and personal playlists are excluded from Git. These checks are independent of the default CI tests.

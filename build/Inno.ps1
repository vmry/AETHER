# Fetch on the build machine only. CI never needs a signing key.
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference='Stop'
$root=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Directory)
if(Test-Path -LiteralPath $root){throw 'Use a new tools folder outside the source tree'}
New-Item $root -ItemType Directory | Out-Null
$zip=Join-Path $root 'inno.zip'
Invoke-WebRequest -Uri 'https://api.nuget.org/v3-flatcontainer/tools.innosetup/7.1.1/tools.innosetup.7.1.1.nupkg' -OutFile $zip -TimeoutSec 120 -AllowInsecureRedirect:$false
if((Get-FileHash $zip).Hash -cne '116CC1548C861F2F9BB9AEF9B3017ED834E49804B6435853A8B6BA2E8F76BA67'){throw 'Unrecognised Inno Setup archive'}
[IO.Compression.ZipFile]::ExtractToDirectory($zip,$root)
(Get-Item -LiteralPath "$root/tools/ISCC.exe").FullName

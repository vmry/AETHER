param([Parameter(Mandatory)][string]$Destination,
      [Parameter(Mandatory)][string]$Compiler,
      [Parameter(Mandatory)][string]$RecoveryCompiler,[string]$SymbolDirectory)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$src=Split-Path $PSScriptRoot -Parent
$target=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if(Test-Path -LiteralPath $target){
    if((Get-Item -LiteralPath $target).LinkType -or (Get-ChildItem -LiteralPath $target -Force)){
        throw 'Use an empty local destination.'
    }
}
$revision=git -C $src rev-parse --verify HEAD
$label=([xml](Get-Content "$src/Directory.Build.props" -Raw)).Project.PropertyGroup.Version
if($revision -cnotmatch '^[a-f0-9]{40}$' -or $label -cnotmatch '^\d+\.\d+\.\d+(?:-beta\.[1-9]\d{0,4})?$'){throw 'Review build identity'}
& "$PSScriptRoot/Package.ps1" -Destination $target -Compiler $Compiler -RecoveryCompiler $RecoveryCompiler -SymbolDirectory $SymbolDirectory
& "$PSScriptRoot/VerifyWinUI.ps1" -Directory $target
$rows=foreach($artifact in Get-ChildItem -LiteralPath $target -File|Sort-Object Name){
    (Get-FileHash $artifact.FullName).Hash.ToLowerInvariant()+"  $($artifact.Name)"
}
if((git -C $src rev-parse --verify HEAD) -cne $revision -or (git -C $src status --porcelain --untracked-files=normal)){throw 'Checkout changed'}
$rows|Set-Content "$target/SHA256SUMS.txt" -Encoding utf8NoBOM
"Verified complete AETHER release for $revision"

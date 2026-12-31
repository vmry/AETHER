param([Parameter(Mandatory)][string]$Output,
      [Parameter(Mandatory)][string]$Compiler)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$cc=Get-Item -LiteralPath $Compiler
if($cc.Name -ine 'gcc.exe' -or ($cc.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Use MSYS2 UCRT64 GCC'}
$target=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if(Test-Path -LiteralPath $target){throw 'Choose a new file for the recovery launcher'}
[void][IO.Directory]::CreateDirectory((Split-Path $target -Parent))
$saved=$env:PATH
try {
    $env:PATH="$($cc.DirectoryName);$saved"
    if((& $cc.FullName -dumpmachine) -cne 'x86_64-w64-mingw32'){throw 'Use a Windows x64 compiler'}
    & $cc.FullName -std=c17 -Wall -Wextra -Werror -Os -fno-ident -fno-builtin -nostdlib -mwindows -s `
       '-Wl,--no-insert-timestamp,--entry,rescue_entry,--nxcompat,--dynamicbase' `
       "$PSScriptRoot/recovery.c" -o $target -lkernel32 -lcrypt32 -lbcrypt -luser32
    if($LASTEXITCODE -or !(Test-Path -LiteralPath $target -PathType Leaf)){throw 'Recovery launcher compilation failed'}
} finally {$env:PATH=$saved}

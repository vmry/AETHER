param([Parameter(Mandatory)][string]$Folder,[string]$RecoveryLauncher)
$ErrorActionPreference='Stop'
$folder=(Resolve-Path -LiteralPath $Folder).Path
# Use a private assembly context. The exception filter in the updater also
# references SqliteException, which a stand-alone PowerShell host cannot resolve.
$context=[Runtime.Loader.AssemblyLoadContext]::new('AETHER package verification',$true)
try{
[void]$context.LoadFromAssemblyPath([IO.Path]::Combine($folder,'Microsoft.Data.Sqlite.dll'))
$core=$context.LoadFromAssemblyPath([IO.Path]::Combine($folder,'AETHER.Core.dll'))
$flags=[Reflection.BindingFlags]'Static,NonPublic,Public'
$preview=$core.GetType('AETHER.Preview',$true)
$resources=$core.GetManifestResourceNames()
$folderId='AETHER-Desktop'
if($preview.GetField('Folder',$flags).GetRawConstantValue() -cne $folderId){throw 'Wrong profile identity'}
if($preview.GetField('Instance',$flags).GetRawConstantValue() -cne "Local\$folderId-"){throw 'Wrong mutex'}
if($resources -notcontains 'AETHER.recovery' -or (Test-Path "$folder/recovery.exe")){throw 'Wrong recovery deployment'}
$stream=$core.GetManifestResourceStream('AETHER.recovery')
try{
    if($stream.Length -lt 1024 -or $stream.Length -gt 1MB -or $stream.ReadByte() -ne 77 -or $stream.ReadByte() -ne 90){throw 'Invalid recovery launcher'}
    $stream.Position=0
    if($RecoveryLauncher -and (Get-FileHash -LiteralPath $RecoveryLauncher).Hash -ne (Get-FileHash -InputStream $stream).Hash){throw 'Embedded launcher mismatch'}
}finally{$stream.Dispose()}
if($resources -notcontains 'AETHER.updateRoot'){throw 'Missing update trust anchor'}
$reader=[IO.StreamReader]::new($core.GetManifestResourceStream('AETHER.updateRoot'))
try{$anchor=$reader.ReadToEnd().Trim()}finally{$reader.Dispose()}
if(!$anchor -or $anchor -cne (Get-Content "$PSScriptRoot/../src/UpdateRoot.txt" -Raw).Trim()){throw 'Unexpected update trust anchor'}
$ecdsa=[Security.Cryptography.ECDsa]::Create()
try{
    $bytes=[Convert]::FromBase64String($anchor)
    $used=0
    $ecdsa.ImportSubjectPublicKeyInfo($bytes,[ref]$used)
    if($ecdsa.KeySize -ne 256 -or $used -ne $bytes.Length){throw 'Invalid update key'}
}finally{$ecdsa.Dispose()}
$key=@($core.GetCustomAttributesData() | Where-Object {$_.AttributeType.Name -eq 'AssemblyMetadataAttribute' -and $_.ConstructorArguments[0].Value -ceq 'PreviewInventoryKey'})
if($key.Count -ne 1 -or $key[0].ConstructorArguments[1].Value -cnotmatch '^[A-F0-9]{182}$'){throw 'Missing per-build public inventory key'}
$manifest=Get-Content "$folder/SBOM.cdx.json" -Raw|ConvertFrom-Json
if($manifest.metadata.component.name -cne "AETHER"){throw 'Wrong SBOM'}
$model='bundled'
$deployment=@($manifest.metadata.component.properties|Where-Object name -eq 'aether:windows-app-sdk')
if($deployment.Count -ne 1 -or $deployment[0].value -cne $model){throw 'Unexpected Windows App SDK model'}
if(!(Test-Path -LiteralPath "$folder/Microsoft.UI.Xaml.dll")){throw 'Wrong WinUI runtime in package'}
$native=$core.GetType('AETHER.NativeClient',$false)
if($native){throw 'Compatibility adapter compiled into Windows-only core'}
if($resources -contains 'AETHER.engine' -or (Test-Path "$folder/engine")){throw 'Unexpected compatibility payload'}
if($manifest.components | Where-Object {$_.name -match '(^|/)(libmpv|libav|av(codec|format|util|filter|device)-|libvlc|ffmpeg|mpv\.exe|vlc\.exe)'}){throw 'Unexpected compatibility module in SBOM'}
$preview.GetMethod('VerifyInventory',$flags).Invoke($null,@($folder,$false))
$preview.GetMethod('VerifyInventory',$flags).Invoke($null,@($folder,$true))
$preview.GetMethod('RequireUpdateChannel',$flags).Invoke($null,@())
$helper=$core.GetType('AETHER.UpdateApply',$true).GetMethod('RunHelper',$flags)
foreach($verb in '--aether-apply','--aether-recover'){
    $argsArray=[object[]]::new(1)
    $argsArray[0]=[string[]]@($verb)
    if($helper.Invoke($null,$argsArray).GetAwaiter().GetResult() -ne 1){throw "Unexpected helper result $verb"}
}
"Verified independent inventory, worker, profile, resources, enabled updates and rejection of both helper commands"
}finally{$context.Unload()}

param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
. "$PSScriptRoot/Privacy.ps1"
$project=([xml](Get-Content "$root/Directory.Build.props" -Raw)).Project.PropertyGroup
$label=$project.Version
$id="AETHER-$label-windows-x64"
$folder=(Get-Item -LiteralPath "$Directory/$id").FullName
Assert-AetherPayload $folder -Portable
$commit=git -C $root rev-parse --verify HEAD
foreach($name in 'AETHER.exe','AETHER.dll','AETHER.Core.dll','AETHER.Engine.dll'){
    $info=[Diagnostics.FileVersionInfo]::GetVersionInfo("$folder/$name")
    if($info.ProductVersion -cne "$label+$commit" -or $info.ProductName -cne $project.Product -or $info.FileVersion -cne $project.FileVersion){
        throw "Application version, product or revision mismatch in $name"
    }
}
$installer=[Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path "$Directory/$id.exe").Path)
if($installer.ProductVersion.Trim() -cne $label -or $installer.FileVersion.Trim() -cne $project.FileVersion -or $installer.ProductName.Trim() -cne $project.Product){
    throw 'Installer and application identity mismatch'
}
foreach($required in 'AETHER.pri','MainWindow.xbf','App.xbf','Microsoft.WinUI.dll','AETHER.Core.dll','AETHER.Engine.dll','AETHER.dll','aether.inventory','aether.signature'){
 if(!(Test-Path -LiteralPath "$folder/$required")){throw "Missing $required"}
}
if(Test-Path "$folder/PresentationFramework.dll"){throw 'Unexpected UI runtime'}
$map=@{}
foreach($line in Get-Content "$Directory/payload.sha256"){
 $digest,$name=$line -split '  ',2
 if($digest -cnotmatch '^[a-f0-9]{64}$' -or $map.ContainsKey($name)){throw 'Invalid inventory'}
 $map.Add($name,$digest)
}
if(Compare-Object @($map.Keys) @(Assert-AetherTree $folder) -CaseSensitive){throw 'File set mismatch'}
$zip=[IO.Compression.ZipFile]::OpenRead((Resolve-Path "$Directory/$id.zip").Path)
try{
 foreach($entry in $zip.Entries){
   if(!$entry.FullName.StartsWith("$id/",[StringComparison]::Ordinal)){throw 'Unexpected folder'}
   $name=$entry.FullName.Substring($id.Length+1)
   if(!$map.ContainsKey($name) -or (Get-FileHash -LiteralPath "$folder/$name").Hash -ne $map[$name]){throw 'Wrong archive input'}
   $stream=$entry.Open()
   try{if([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) -ne $map[$name]){throw 'Archive file mismatch'}}
   finally{$stream.Dispose()}
   $map.Remove($name)
 }
 if($map.Count){throw 'Incomplete archive'}
}finally{$zip.Dispose()}
Assert-AetherData "$id.exe" ([IO.File]::ReadAllBytes((Resolve-Path "$Directory/$id.exe").Path)) -Executable
& "$PSScriptRoot/VerifyRelease.ps1" -Folder $folder
if((Get-FileHash "$folder/SBOM.cdx.json").Hash -ne (Get-FileHash "$Directory/SBOM.cdx.json").Hash){throw 'SBOM mismatch'}
"Verified WinUI application, inventory and portable ZIP for $label at $commit"

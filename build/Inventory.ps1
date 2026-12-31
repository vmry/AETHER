param([Parameter(Mandatory)][string]$Payload,[Parameter(Mandatory)][string]$OutFile,[Parameter(Mandatory)][string]$Label,[switch]$FrameworkDependent)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/Privacy.ps1"
if($FrameworkDependent){Use-AetherFrameworkRuntime}
$root=Split-Path $PSScriptRoot -Parent
$packages=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{Join-Path $HOME '.nuget\packages'}
$components=[Collections.Generic.List[object]]::new()
function Add-Component([string]$Name,[string]$Version,[string]$License,[string]$Location,[string]$Digest='') {
    $entry=[ordered]@{type='library';'bom-ref'="$Name@$Version";name=$Name;version=$Version}
    if ($License) { $entry.licenses=@([ordered]@{expression=$License}) }
    if ($Location.StartsWith('pkg:')) {$entry.purl=$Location}
    elseif($Location){$entry.externalReferences=@([ordered]@{type='distribution';url=$Location})}
    if ($Digest) {$entry.hashes=@([ordered]@{alg='SHA-256';content=$Digest.ToLowerInvariant()})}
    $components.Add($entry)
}
$locked=(Get-Content "$root/winui/packages.lock.json" -Raw | ConvertFrom-Json -AsHashtable).dependencies
$nuget=@{}
$direct=@('Microsoft.NETCore.App.Runtime.win-x64','Microsoft.Windows.SDK.NET.Ref','AETHER.Engine','Windows')
Add-Component 'AETHER.Engine' $Label 'GPL-3.0-or-later' '' (Get-FileHash "$Payload/AETHER.Engine.dll").Hash
$components[-1].properties=@([ordered]@{name='aether:backend';value='windows'},
    [ordered]@{name='aether:implementation';value='AETHER ENGINE, Windows Media Foundation and Direct3D 11'},
    [ordered]@{name='aether:review';value='ETSI TS 102 114 V1.5.1 Annex D and ITU-T H.264 (08/2021) numeric parameters. See THIRD_PARTY_NOTICES.md.'})
foreach($source in 'DtsTables.cs','AvcTables.cs','AvcCabac.cs','AvcRgbDecoder.cs','AvcDepth.cs','AvcFilter.cs'){
    $text=[IO.File]::ReadAllText("$root/engine/$source").Replace("`r`n","`n")
    $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($text))).ToLowerInvariant()
    $components[-1].properties+=@([ordered]@{name="aether:parameters:$source";value="sha256:$hash"})
}
$depends=@{}
foreach($row in Import-Csv "$root/build/evidence/nuget.csv"){
    $name=$row.Package
    $v=$row.Version
    if($nuget.ContainsKey($name)){throw "Duplicate package $name"}
    $nuget[$name]=$row
    $path=Join-Path $packages ("$name/$v/$name.$v.nupkg".ToLowerInvariant())
    $hash=(Get-FileHash -LiteralPath $path).Hash
    if($hash -ne $row.NuGetPackageSHA256){throw "Unverified NuGet package $name"}
    Add-Component $name $v $row.License "pkg:nuget/$name@$v" $hash
    if($row.License -like 'LicenseRef-*'){
        $components[-1].licenses=@([ordered]@{license=[ordered]@{name=$row.License.Substring(11).Replace('-',' ');url="https://www.nuget.org/packages/$name/$v/License"}})
    }
}
foreach($tfm in $locked.Values){
    foreach($name in $tfm.Keys){
        $node=$tfm[$name]
        if($node.type -eq 'Project'){if($node.dependencies){$direct+=@($node.dependencies.Keys)}; continue}
        if($nuget[$name].Version -cne $node.resolved){throw "Lock mismatch for $name"}
        if($node.type -eq 'Direct'){$direct+=$name}
        if(!$depends.ContainsKey($name)){$depends[$name]=@()}
        if($node.dependencies){$depends[$name]+=@($node.dependencies.Keys)}
    }
}
if($nuget.Count -ne ($depends.Count+2)){throw 'Unexpected NuGet package'}
$depends['SQLitePCLRaw.provider.winsqlite3']+='winsqlite3'
Add-Component 'winsqlite3' 'Windows system component' '' 'https://learn.microsoft.com/dotnet/standard/data/sqlite/custom-versions'
Add-Component 'Windows' 'x64' '' ''
$components[-1].type='operating-system'
$main=[ordered]@{type='application';name="AETHER";version=$Label;'bom-ref'='AETHER';licenses=@([ordered]@{expression='GPL-3.0-or-later'})}
$model=if($FrameworkDependent){'framework-dependent'}else{'bundled'}
$main.properties=@([ordered]@{name='aether:windows-app-sdk';value=$model})
$product=[Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path "$Payload/AETHER.exe").Path)
$parts=$product.ProductVersion -split '\+',2
if($parts.Count -ne 2 -or $parts[0] -cne $Label -or $parts[1] -cnotmatch '^[a-f0-9]{40}$'){throw 'Cannot determine SBOM revision'}
$main.properties+=[ordered]@{name='aether:source-revision';value=$parts[1]}
$main.externalReferences=@([ordered]@{type='vcs';url="https://github.com/vmry/AETHER/commit/$($parts[1])"})
if($FrameworkDependent){
    $direct+='Microsoft.WindowsAppRuntime.1.8'
    Add-Component 'Microsoft.WindowsAppRuntime.1.8' '8000.994.2142.0' '' 'https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads-archive'
    $components[-1].properties=@([ordered]@{name='aether:distribution';value='External prerequisite, x64, minimum version on the stable 1.8 branch'})
}
$refs=@{}
foreach ($part in $components) { $refs[$part.name]=$part.'bom-ref' }
$edges=@([ordered]@{ref='AETHER';dependsOn=@($direct|Sort-Object -Unique|ForEach-Object {$refs[$_]})})
foreach($name in $depends.Keys|Sort-Object){
    $links=@($depends[$name]|Sort-Object -Unique|ForEach-Object {$refs[$_]})
    if($links.Count){$edges+=[ordered]@{ref=$refs[$name];dependsOn=$links}}
}
$edges+=[ordered]@{ref=$refs['AETHER.Engine'];dependsOn=@($refs['Windows'])}
$ids=@($components | ForEach-Object {$_.'bom-ref'})+@('AETHER')
if(($ids|Sort-Object -Unique).Count -ne $ids.Count){throw 'Duplicate bill of materials component'}
foreach($edge in $edges){
    foreach($ref in @($edge.ref)+@($edge.dependsOn)){
        if(!$ref -or $ref -cnotin $ids){throw 'Unresolved dependency reference'}
    }
}
$origins=@{}
foreach($row in Import-Csv "$root/build/evidence/runtime.csv"){
    if($origins.ContainsKey($row.file)){throw "Duplicate origin $($row.file)"}
    $name,$version=$row.package -split '/',2
    if($nuget[$name].Version -cne $version -or $nuget[$name].NuGetPackageSHA256 -cne $row.archiveSha256 -or
       $row.terms -cne $nuget[$name].License){throw "Package mismatch for $($row.file)"}
    if($runtime.ContainsKey($row.file)){$origins[$row.file]=$row}
}
$files=@{}
foreach($line in Get-Content "$PSScriptRoot/$runtimeFile"){
    $expected,$file=$line -split '  ',2
    if(!$runtime.ContainsKey($file)){continue}
    if($files.ContainsKey($file)){throw "Duplicate runtime entry $file"}
    $files[$file]=$expected
}
$expectedCount=if($FrameworkDependent){229}else{507}
if($origins.Count -ne $expectedCount -or $files.Count -ne ($expectedCount+10)){throw 'Incomplete runtime map'}
foreach($required in $noticeSources+@('WinUILicenses/Packages.csv','WinUILicenses/SHA256SUMS.txt',
    'WinUILicenses/README.md')){
    $files[$required]='app'
}
foreach($file in Get-ChildItem "$root/licenses" -File -Recurse){
    $relative=[IO.Path]::GetRelativePath($root,$file.FullName).Replace('\','/')
    if($relative -cnotin $noticeSources){continue}
    $files[$relative]=(Get-FileHash -LiteralPath $file.FullName).Hash
}
foreach($record in Import-Csv "$root/build/evidence/winui-notices.csv"){
    if($record.Files){foreach($file in $record.Files -split ' \| '){$files["WinUILicenses/$($record.Package)/$($record.Version)/$file"]='notice'}}
}
foreach($key in $files.Keys|Sort-Object){
    $item=Get-Item -LiteralPath "$Payload/$key" -Force
    if($item.LinkType -or $item.PSIsContainer){throw "Unexpected file type $key"}
    $digest=(Get-FileHash -LiteralPath $item.FullName).Hash.ToLowerInvariant()
    $expected=$files[$key]
    if($expected -notin 'app','notice' -and $expected -ne $digest){throw "File hash mismatch $key"}
    $row=$origins[$key]
    $origin='AETHER'
    if($row){
        if($row.sha256 -ne $digest){throw "Unverified runtime origin $key"}
        $origin=$row.package.Replace('/','@')
        $origins.Remove($key)
    }elseif($expected -notin 'app','notice' -and $key -notlike 'licenses/*'){
        throw "Missing runtime origin $key"
    }
    $components.Add([ordered]@{type='file';'bom-ref'="file/$key";name=$key;hashes=@([ordered]@{alg='SHA-256';content=$digest});properties=@([ordered]@{name='aether:distribution';value=$origin})})
}
if($origins.Count){throw 'Unused runtime origin'}
foreach($entry in Get-ChildItem -LiteralPath $Payload -Force){
    if($entry.LinkType){throw 'No links allowed in a release payload'}
    if($entry.PSIsContainer -and $entry.Name -eq 'Profile'){continue}
    if(!$entry.PSIsContainer -and $entry.Name -match '^(SBOM\.cdx\.json|portable\.flag|aether\.(inventory|signature)|unins\d{3}\.(exe|dat|msg))$'){continue}
    $items=if($entry.PSIsContainer){Get-ChildItem $entry.FullName -Recurse -Force}else{$entry}
    foreach($item in $items){
        if($item.LinkType){throw 'No links allowed in a release payload'}
        if($item.PSIsContainer){continue}
        $path=[IO.Path]::GetRelativePath((Resolve-Path -LiteralPath $Payload).Path,$item.FullName).Replace('\','/')
        if(!$files.ContainsKey($path)){throw "Unlisted file $path"}
    }
}
$bom=[ordered]@{bomFormat='CycloneDX';specVersion='1.6';version=1;metadata=[ordered]@{component=$main;tools=[ordered]@{components=@([ordered]@{type='application';name='Inno Setup';version='7.1.1'},[ordered]@{type='application';name='.NET SDK';version=(& dotnet --version)})}};components=$components.ToArray();dependencies=$edges;compositions=@([ordered]@{aggregate='incomplete';assemblies=@('AETHER')})}
$bom | ConvertTo-Json -Depth 15 | Set-Content -Encoding utf8NoBOM -LiteralPath $OutFile

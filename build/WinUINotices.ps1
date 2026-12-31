[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination,[string]$PackageRoot=$env:NUGET_PACKAGES)
$ErrorActionPreference='Stop'
if(!$PackageRoot){$PackageRoot=Join-Path $HOME '.nuget/packages'}
$target=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if(Test-Path -LiteralPath $target){
    if((Get-Item -LiteralPath $target).LinkType -or (Get-ChildItem -LiteralPath $target -Force)){
        throw 'Use an empty WinUILicenses destination'
    }
}
[void][IO.Directory]::CreateDirectory($target)
$packages=@{}
foreach($line in Import-Csv "$PSScriptRoot/evidence/nuget.csv"){$packages[$line.Package]=$line}
$records=Import-Csv "$PSScriptRoot/evidence/winui-notices.csv"
if($records.Count -ne 15){throw 'Incomplete WinUI license index'}
$lines=foreach($record in $records){
    $id=$record.Package
    $v=$record.Version
    if($id -cnotmatch '^[\w.]+$' -or $v -cnotmatch '^[\d.]+$' -or $packages[$id].Version -cne $v -or
       $packages[$id].NuGetPackageSHA256 -cne $record.NuGetPackageSHA256){throw "Unverified license source $id"}
    $source=Join-Path $PackageRoot ("$id/$v/$id.$v.nupkg".ToLowerInvariant())
    if((Get-FileHash -LiteralPath $source).Hash -ne $record.NuGetPackageSHA256){throw "Package mismatch $id"}
    if(!$record.Files){
        if($record.DeclaredLicense -cne 'https://aka.ms/WinSDKLicenseURL'){throw "Missing terms $id"}
        continue
    }
    $zip=[IO.Compression.ZipFile]::OpenRead($source)
    try{
        foreach($file in $record.Files -split ' \| '){
            if($file -notmatch '^(tools/)?[a-z0-9._-]+\.txt$'){throw "Unexpected notice $file"}
            $member=$zip.GetEntry($file)
            if(!$member){throw "Missing $id/$file"}
            $relative="$id/$v/$file"
            $path=Join-Path $target $relative
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
            [IO.Compression.ZipFileExtensions]::ExtractToFile($member,$path,$false)
            (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant()+'  '+$relative
        }
    }finally{$zip.Dispose()}
}
if($lines.Count -ne 22){throw 'Expected 22 original package notices'}
$lines | Sort-Object -CaseSensitive -Culture en-US | Set-Content -Encoding utf8NoBOM "$target/SHA256SUMS.txt"
Copy-Item -LiteralPath "$PSScriptRoot/evidence/winui-notices.csv" -Destination "$target/Packages.csv"
@"
# Windows UI dependencies

Packages.csv records the package versions and hashes. SHA256SUMS.txt lists the
unmodified license and notice files included here. For the two packages whose
metadata supplies only a license URL, read the [Windows SDK terms](https://aka.ms/WinSDKLicenseURL).
The SDK and Windows App SDK are separate Microsoft products. See also
[the application notices](../build/WINDOWS-NOTICES.md) and [the component terms](../licenses/).
"@ | Set-Content -Encoding utf8NoBOM "$target/README.md"

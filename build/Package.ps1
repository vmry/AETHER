param([Parameter(Mandatory)][string]$Destination,
      [Parameter(Mandatory)][string]$Compiler,
      [Parameter(Mandatory)][string]$RecoveryCompiler,[string]$SymbolDirectory)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$root=Split-Path $PSScriptRoot -Parent
$resolve=$ExecutionContext.SessionState.Path
$Destination=$resolve.GetUnresolvedProviderPathFromPSPath($Destination)
$Compiler=(Get-Item -LiteralPath $Compiler).FullName
$RecoveryCompiler=(Get-Item -LiteralPath $RecoveryCompiler).FullName
if($SymbolDirectory){
    $SymbolDirectory=$resolve.GetUnresolvedProviderPathFromPSPath($SymbolDirectory)
    foreach($dir in $root,$Destination){
        if(![IO.Path]::GetRelativePath($dir,$SymbolDirectory).StartsWith('..\') -and [IO.Path]::GetPathRoot($dir) -eq [IO.Path]::GetPathRoot($SymbolDirectory)){
            throw 'Keep symbols outside the project and distribution.'
        }
    }
    if(Test-Path -LiteralPath $SymbolDirectory){throw 'Use a new private symbol directory'}
}
$signer=$null
Push-Location $root
try {
    # The source archive comes from HEAD. Reject a divergent tree and ignored files in copied directories.
    if (!(Test-Path .git) -or (git status --porcelain --untracked-files=normal)) { throw 'Package a clean, committed checkout' }
    if (git ls-files --others --ignored --exclude-standard -- licenses docs art) { throw 'Ignored files in distribution directories' }
    . ./build/Privacy.ps1
    & ./build/Preflight.ps1 -Full
    $revision=git rev-parse --verify HEAD
    $label=([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $fileVersion=([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.FileVersion
    $Destination=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
    $prefix="AETHER-$label"
    $identity='AETHER-Desktop'
    if(!(Get-Content 'src/UpdateRoot.txt' -Raw).Trim()){throw 'Missing update trust anchor'}
    $launcher=Join-Path $root "artifacts/recovery/$([Guid]::NewGuid().ToString('N'))/recovery.exe"
    & ./build/Recovery.ps1 -Compiler $RecoveryCompiler -Output $launcher
    $portable=Join-Path $Destination "$prefix-windows-x64"
    if ((Test-Path -LiteralPath $Destination) -and (Get-ChildItem -LiteralPath $Destination -Force)){throw 'Use a fresh destination to avoid packaging user data'}
    New-Item $portable -ItemType Directory -Force | Out-Null
    $compilerFile = Get-Item -LiteralPath $Compiler
    if($compilerFile.Name -ne 'ISCC.exe' -or (Get-AuthenticodeSignature -LiteralPath $compilerFile.FullName).Status -ne 'Valid') {throw 'Untrusted installer compiler'}
    if((Get-FileHash $compilerFile.FullName).Hash -ne 'E0F9F1DC32032650C6629F6DEE41EB6D20BA140E4E3C07C25D8A24F9BA781644'){throw 'Unexpected setup compiler'}
    # Tests also compile the core with full debugging information. A change to
    # DebugType alone does not invalidate all incremental compiler outputs.
    $common=@('-p:Platform=x64','-m:1')
    $packages=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{Join-Path $HOME '.nuget/packages'}
    dotnet restore winui/AETHER.WinUI.csproj @common --locked-mode -s $packages
    dotnet clean winui/AETHER.WinUI.csproj -c Release @common -v:q
    # A one-use inventory signer. No access to production signing keys and no
    # private key file. The updater does not trust this key.
    $signer=[Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    $public=[Convert]::ToHexString($signer.ExportSubjectPublicKeyInfo())
    dotnet publish winui/AETHER.WinUI.csproj -c Release @common "-p:PreviewInventoryKey=$public" "-p:RecoveryLauncher=$launcher" -p:ReleaseChannel=true -p:DebugType=portable -p:DebugSymbols=true -p:CopyOutputSymbolsToPublishDirectory=false -p:ContinuousIntegrationBuild=true -p:UseSharedCompilation=false --no-restore -p:PlayerTests=false -o $portable
    Assert-AetherPayload $portable -Published
    if($SymbolDirectory){
        $acl=[Security.AccessControl.DirectorySecurity]::new()
        $acl.SetAccessRuleProtection($true,$false)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            [Security.Principal.WindowsIdentity]::GetCurrent().User,'FullControl','ContainerInherit, ObjectInherit','None','Allow'))
        $symbols=[IO.DirectoryInfo]::new($SymbolDirectory)
        [IO.FileSystemAclExtensions]::Create($symbols,$acl)
        if(!(Get-Acl -LiteralPath $symbols.FullName).AreAccessRulesProtected){throw 'Use a private NTFS symbol folder'}
        $build='winui/bin/WindowsOnly/x64/Release/net10.0-windows10.0.19041.0/win-x64'
        $symbolFiles=foreach($name in 'AETHER','AETHER.Core','AETHER.Engine'){
            if((Get-FileHash "$portable/$name.dll").Hash -ne (Get-FileHash "$build/$name.dll").Hash){throw 'Inconsistent symbol source'}
            Copy-Item -LiteralPath "$build/$name.pdb" -Destination $symbols.FullName
            $pe=[Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead("$portable/$name.dll"))
            try{
                $entry=$pe.ReadDebugDirectory()|Where-Object Type -eq CodeView
                $code=$pe.ReadCodeViewDebugDirectoryData($entry)
                $pdb=[Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream([IO.File]::OpenRead("$SymbolDirectory/$name.pdb"))
                try{
                    $id=[Reflection.Metadata.BlobContentId]::new($pdb.GetMetadataReader().DebugMetadataHeader.Id)
                    if($code.Guid -ne $id.Guid -or $entry.Stamp -ne $id.Stamp){throw "Wrong PDB for $name"}
                }finally{$pdb.Dispose()}
            }finally{$pe.Dispose()}
            foreach($file in "$portable/$name.dll","$($symbols.FullName)/$name.pdb"){
                (Get-FileHash $file).Hash.ToLowerInvariant()+'  '+[IO.Path]::GetFileName($file)
            }
        }
        @("$label+$revision")+$symbolFiles|Set-Content "$SymbolDirectory/BUILD.txt" -Encoding utf8NoBOM
    }
    function Copy-ReviewedSource([string]$Relative,[string]$Dest,[string]$OutputName=$Relative) {
        if($Relative -cnotin $approvedPaths){throw 'Unreviewed source'}
        $path=Join-Path $Dest $OutputName
        New-Item -ItemType Directory -Path (Split-Path $path) -Force | Out-Null
        $data=[IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Relative).Path)
        Assert-AetherData $Relative $data
        [IO.File]::WriteAllBytes($path,$data)
    }
    foreach($name in $noticeSources){Copy-ReviewedSource $name $portable}
    & ./build/WinUINotices.ps1 -Destination "$portable/WinUILicenses"
    & ./build/Inventory.ps1 -Payload $portable -OutFile "$Destination/SBOM.cdx.json" -Label $label
    Copy-Item "$Destination/SBOM.cdx.json" $portable
    $sealed=@("$identity $label+$revision")
    $sealed+=@(Assert-AetherTree $portable|Sort-Object|ForEach-Object{
        (Get-FileHash -LiteralPath "$portable/$_").Hash.ToLowerInvariant()+'  '+$_
    })
    $bytes=[Text.Encoding]::UTF8.GetBytes(($sealed -join [char]10)+[char]10)
    [IO.File]::WriteAllBytes("$portable/aether.inventory",$bytes)
    $signature=$signer.SignData($bytes,[Security.Cryptography.HashAlgorithmName]::SHA256)
    [IO.File]::WriteAllText("$portable/aether.signature",[Convert]::ToBase64String($signature))
    $signer.Dispose()
    $signer=$null
    Assert-AetherPayload $portable
    [void][IO.Directory]::CreateDirectory("$root/artifacts/setup")
    $fileList=Join-Path $root 'artifacts/setup/release-files.lst'
    Write-AetherSetupList $portable $fileList
    & $Compiler -q "-dFileList=$fileList" "-dPayload=$portable" "-dBuildLabel=$label" "-dAppFileVersion=$fileVersion" "-o$Destination" build/AETHER.iss
    Set-Content (Join-Path $portable 'portable.flag') $identity
    Assert-AetherPayload $portable -Portable
    & ./build/VerifyRelease.ps1 -Folder $portable -RecoveryLauncher $launcher
    $inventory=@($runtime.Keys)+$notices+@('SBOM.cdx.json','aether.inventory','aether.signature','portable.flag') | Sort-Object | ForEach-Object {Get-Item -LiteralPath (Join-Path $portable $_)} | ForEach-Object {
        (Get-FileHash $_.FullName).Hash.ToLowerInvariant()+'  '+[IO.Path]::GetRelativePath($portable,$_.FullName).Replace('\','/')
    }
    $inventory | Set-Content -Encoding utf8NoBOM "$Destination/payload.sha256"
    $archive=[IO.Compression.ZipFile]::Open("$Destination/$prefix-windows-x64.zip",[IO.Compression.ZipArchiveMode]::Create)
    try{
        foreach($row in $inventory){
            $digest,$relative=$row -split '  ',2
            $path=Join-Path $portable $relative
            if((Get-FileHash -LiteralPath $path).Hash -ne $digest){throw 'Payload changed while packaging'}
            $entry=$archive.CreateEntry("$prefix-windows-x64/$relative",[IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime=[DateTimeOffset]::FromUnixTimeSeconds(1780272000)
            $dataStream=[IO.File]::OpenRead($path)
            try{
                $zipStream=$entry.Open()
                try{$dataStream.CopyTo($zipStream)}finally{$zipStream.Dispose()}
            }finally{$dataStream.Dispose()}
        }
    }finally{$archive.Dispose()}
    $targets=@("$prefix-windows-x64.zip","SBOM.cdx.json","payload.sha256")
    $targets+="$prefix-windows-x64.exe"
    foreach($name in $targets){
        (Get-FileHash "$Destination/$name").Hash.ToLowerInvariant()+"  $name"
    }
    if((git rev-parse HEAD) -cne $revision -or (git status --porcelain --untracked-files=normal)){throw 'Checkout changed'}
}finally{if($signer){$signer.Dispose()};Pop-Location}

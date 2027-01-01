# Shared by MSBuild, setup tests, package creation and archive inspection.

$policy=Split-Path $PSScriptRoot -Parent
$approvedPaths=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'source-inputs.txt')
$assets=@{}
foreach($line in Get-Content -LiteralPath (Join-Path $PSScriptRoot 'artwork.sha256')){
    $digest,$name=$line -split '  ',2
    $assets[$name]=$digest
}
$runtime=@{}
$runtimeFile='runtime-windows-x64.txt'
foreach($line in Get-Content -LiteralPath (Join-Path $PSScriptRoot $runtimeFile)){
    $digest,$name=$line -split '  ',2
    $runtime[$name]=$digest
}
# Reduce the exact, hash-locked x64 manifest to the files retained by the
# shared-runtime publish. Every retained file still uses its full-build hash.
function Use-AetherFrameworkRuntime {
    $keep=@(Get-Content -LiteralPath "$PSScriptRoot/framework-runtime.txt")
    if(($keep|Sort-Object -Unique).Count -ne 32){throw 'Review shared WinUI projection list'}
    foreach($row in Import-Csv "$PSScriptRoot/evidence/runtime.csv"){
        if($row.package -like 'Microsoft.WindowsAppSDK*' -and $row.file -cnotin $keep){
            $runtime.Remove($row.file)
        }
    }
    if($runtime.Count -ne 239 -or $runtime.ContainsKey('Microsoft.UI.Xaml.dll') -or
       !$runtime.ContainsKey('Microsoft.WindowsAppRuntime.Bootstrap.dll')){
        throw 'Unexpected shared WinUI manifest'
    }
}
$fixtures=@(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'reviewed-fixtures.txt'))
$noticeSources=@('LICENSE','THIRD_PARTY_NOTICES.md','build/WINDOWS-NOTICES.md','licenses/apache-2.0.txt','licenses/dotnet-third-party.txt',
    'licenses/dotnet.txt','licenses/efcore.txt','licenses/innosetup.txt')
$notices=$noticeSources+@('WinUILicenses/Packages.csv','WinUILicenses/SHA256SUMS.txt','WinUILicenses/README.md')
foreach($record in Import-Csv "$PSScriptRoot/evidence/winui-notices.csv"){
    if($record.Files){foreach($file in $record.Files -split ' \| '){$notices+="WinUILicenses/$($record.Package)/$($record.Version)/$file"}}
}
$assets['AETHER.ico']=$assets['art/AETHER.ico']
function Assert-AetherName([string]$Path) {
    if($runtime.ContainsKey($Path) -and $runtime[$Path] -match '^[a-f0-9]{64}$'){return}
    if (!$Path -or $Path -match '(^[./\\]|[:\\*?|"<>#]|(^|/)\.\.?(/|$)|(^|/)(Profiles?(?:-Design[0-9]+|[0-9]+)?|AETHER-Design[0-9]+|AppData|MigrationBackups|\.env|\.git|obj|bin|native|artifacts|secrets|credentials|recordings)(/|$)|\.(?:db[0-9-]*|sqlite.*|pfx|p12|user|pem|key|log|private|bak|dmp|mp4|ts|mkv|m3u8?|trbackup|trconfig|7z|zip)(?:$|[.-]))' -and $Path -notmatch '^\.(?:github/(?:ISSUE_TEMPLATE/|workflows/)?[a-zA-Z0-9_-]+\.(?:md|yml)$|gitignore$|gitattributes$|editorconfig$|mailmap$)'){throw 'Private or unexpected filename blocked'}
}
function Assert-AetherData([string]$Name,[byte[]]$Data,[switch]$Executable) {
    Assert-AetherName $Name
    if($Name -match '\.(png|ico)$'){
        if(!$assets.ContainsKey($Name) -or [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Data)) -ne $assets[$Name]){throw "Unreviewed artwork $Name"}
        return
    }
    if($Executable -and $Name -like '*-windows-x64.exe'){
        if ($Data.Length -gt 250MB -or $Data[0] -ne 77 -or $Data[1] -ne 90){throw 'Invalid installer image'}
        # The compressed file list is also checked after installation, byte for byte.
        for($offset=0;$offset -lt $Data.Length;$offset+=2MB){
           $count=[Math]::Min(2MB+512,$Data.Length-$offset)
           foreach($encoding in [Text.Encoding]::ASCII,[Text.Encoding]::Unicode){
               $text=$encoding.GetString($Data,$offset,$count)
               if($text -match '(?i)[a-z]:[\\/]+Users[\\/]+|-----BEGIN\sPRIVATE KEY-----|github_pat_[a-z0-9_]{40,}|SQLite format 3\x00'){throw 'Sensitive installer evidence'}
           }
        }
        return
    }
    if($Data.Length -gt 33554432){throw "Review oversized input $Name"}
    $body=[Text.Encoding]::UTF8.GetString($Data)
    if($Name -cin 'AETHER.pri','App.xbf','MainWindow.xbf'){
        if ($Data.Length -lt 100 -or $body.StartsWith('SQLite format 3')){throw "Unknown resource $Name"}
        $body += [Text.Encoding]::Unicode.GetString($Data) + [Text.Encoding]::Unicode.GetString($Data,1,$Data.Length-1)
    }elseif($Executable){
        if($Data.Length -lt 100 -or $Data[0] -ne 77 -or $Data[1] -ne 90){throw "Invalid application image $Name"}
        $body += [Text.Encoding]::Unicode.GetString($Data) + [Text.Encoding]::Unicode.GetString($Data,1,$Data.Length-1)
    }elseif($body.Contains([char]0) -or $body.StartsWith('SQLite format 3')){throw "Unrecognised binary $Name"}
    if($body -match '(?i)[a-z]:[\\/][^\x00\r\n]{1,250}AETHER(?:\.Core)?\.pdb|[a-z]:[\\/]+Users[\\/]+|/home/[a-z0-9._-]+/|/Users/[\w-]+/|-----BEGIN (?:OPENSSH |RSA |EC )?PRIVATE KEY-----|gh[pousr]_[a-z0-9]{28,}|github_pat_[a-z0-9_]{40,}|AKIA[A-Z0-9]{16}|Bearer\s+[a-zA-Z0-9._-]{24,}|#EXTM3U\s*[\r\n]+#EXTINF|"(?:username|password|access_token|api_key)"\s*:\s*"[^"\s]{4,}"'){
        throw "Sensitive content $Name"
    }
    if($body -match '(?i)https?://(?:(?:10|192\.168|172\.(?:1[6-9]|2\d|3[01]))\.|[a-z0-9-]+\.local[:/])|https?://[^\s/:@]{2,64}:[^\s/@]{2,96}@|https?://[a-z0-9.-]+[:/][^ "<>\\]*[?&](?:username|password|token|key|auth)=[^ &"\\]{3,}|https?://[a-z0-9.-]+(?::\d+)?/(?:live|series|movie)/[^/$"{\s]+/[^/$"{\s]+/'){
        $canonical=[Text.Encoding]::UTF8.GetBytes($body.Replace([string][char]13,''))
        $header=[Text.Encoding]::ASCII.GetBytes("blob "+$canonical.Length+[char]0)
        $object=[Convert]::ToHexString([Security.Cryptography.SHA1]::HashData([byte[]]($header+$canonical)))
        if(!($fixtures|Where-Object { $_.EndsWith(" $object $Name",[StringComparison]::OrdinalIgnoreCase) })){throw "Sensitive address $Name"}
    }
}
function Assert-AetherTree([string]$Root) {
    $items=[Collections.Generic.Stack[IO.DirectoryInfo]]::new()
    $items.Push((Get-Item -LiteralPath $Root -Force))
    while($items.Count){
        $node=$items.Pop()
        if($node.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked input folder'}
        foreach($file in $node.EnumerateFileSystemInfos()){
            if($file.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked package input'}
            $name=[IO.Path]::GetRelativePath($Root,$file.FullName).Replace('\','/')
            Assert-AetherName $name
            if($file -is [IO.DirectoryInfo]){$items.Push($file)}else{$name}
        }
    }
}
function Assert-AetherSource([switch]$Full) {
    $list=if($Full){$approvedPaths}else{@($approvedPaths |Where-Object {$_ -match '^(src/|tests/|core/|winui/|validation/|docs/(help|user|release|development)/|docs/USER_GUIDE\.md$|art/|[^/]+$)'})}
    foreach($name in $list){
        Assert-AetherName $name
        if(!$Full -and $name -match '\.(cs|xaml)$' -and !(Test-Path -LiteralPath (Join-Path $policy $name))){continue}
        $file=Get-Item -LiteralPath (Join-Path $policy $name) -Force -ErrorAction Stop
        if($file.Attributes -band [IO.FileAttributes]::ReparsePoint -or $file.Length -gt 33554432){throw 'Suspicious input file'}
        Assert-AetherData $name ([IO.File]::ReadAllBytes($file.FullName))
    }
    foreach($key in 'src','tests','core','winui','validation','art','engine','engine/windows','validation/Harness'){
        if ($key -in 'engine/windows','validation/Harness' -and !(Test-Path -LiteralPath (Join-Path $policy $key))){continue}
        $folder=Get-Item -LiteralPath (Join-Path $policy $key)
        if($folder.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Invalid source root'}
        foreach($entry in $folder.EnumerateFileSystemInfos()){
            if($entry.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked input'}
            if($entry -is [IO.DirectoryInfo] -and $entry.Name -in 'bin','obj' -and $key -in 'src','tests','core','winui','engine','validation/Harness'){continue}
            if($entry -is [IO.DirectoryInfo] -and "$key/$($entry.Name)" -cin 'engine/windows','validation/Harness'){continue}
            # Ordinary local compile checks new sources before the final
            # exact allowlist is frozen. Packaging always calls -Full.
            if(!$Full -and $entry -is [IO.FileInfo] -and $entry.Name -match '\.(cs|csproj|xaml)$|^packages\.lock\.json$'){
                $relative="$key/$($entry.Name)"
                Assert-AetherName $relative
                if($relative -cnotin $approvedPaths -or $key -eq 'engine'){Assert-AetherData $relative ([IO.File]::ReadAllBytes($entry.FullName))}
                continue
            }
            if("$key/$($entry.Name)" -cnotin $approvedPaths){throw 'Unapproved build input'}
        }
    }
    if($Full) {
        $current=@(git -C $policy ls-files)
        if ($LASTEXITCODE -ne 0 -or (Compare-Object @($approvedPaths) $current -CaseSensitive)){throw 'Review the source allowlist'}
    }
}
function Assert-AetherPayload([string]$Root,[switch]$Published,[switch]$Portable) {
    $actual=@(Assert-AetherTree $Root)
    $expected=@($runtime.Keys)
    if(!$Published){ $expected+=$notices; $expected+=@('SBOM.cdx.json','aether.inventory','aether.signature') }
    if($Portable){$expected+='portable.flag'}
    $diff=Compare-Object $actual $expected -CaseSensitive
    if ($diff){throw "Unexpected or missing payload file: $(@($diff.InputObject|Select-Object -First 10) -join ', ')"}
    foreach($name in $actual){
        $path=Join-Path $Root $name
        if($runtime[$name] -and $runtime[$name] -ne 'app'){
            if((Get-FileHash -LiteralPath $path).Hash -ne $runtime[$name]){throw "Unverified runtime $name"}
        }else{
            Assert-AetherData $name ([IO.File]::ReadAllBytes($path)) -Executable:($name -match '\.(exe|dll)$')
        }
    }
}
function Write-AetherSetupList([string]$Root,[string]$OutFile) {
    $names=@($runtime.Keys)+$notices+@('SBOM.cdx.json','aether.inventory','aether.signature') | Sort-Object
        $names=@($names | Where-Object {$_ -notin 'AETHER.dll','AETHER.exe'})+@('AETHER.dll','AETHER.exe')

    if(!$runtime.ContainsKey('Microsoft.UI.Xaml.dll')){
        $gate='Microsoft.WindowsAppRuntime.Bootstrap.dll'
        $names=@($gate)+@($names|Where-Object {$_ -ne $gate})
    }
    $checks=[Collections.Generic.List[string]]::new()
    $lines=foreach($name in $names){
        $filename=$name.Replace('/','\')
        $path=Join-Path $Root $filename
        $subfolder=[IO.Path]::GetDirectoryName($filename)
        $suffix=if($subfolder){"\$subfolder"}else{''}
        if(!(Test-Path -LiteralPath $path -PathType Leaf)){throw 'Required setup input missing'}
            $digest=(Get-FileHash -LiteralPath $path).Hash
            $checks.Add("VerifyInstalled('$filename', '$digest');")

        'Source: "{#Payload}\'+$filename+'"; DestDir: "{app}'+$suffix+'"; Flags: ignoreversion'
    }
    $lines | Set-Content -LiteralPath $OutFile -Encoding utf8NoBOM
    $checks | Set-Content -LiteralPath "$OutFile.verify" -Encoding utf8NoBOM
}

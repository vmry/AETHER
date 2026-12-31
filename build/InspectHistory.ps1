param([string]$OutFile='')
$ErrorActionPreference='Stop'
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location $root
try {
    $items=@(git rev-list --objects --all)
    if($LASTEXITCODE -ne 0){throw 'Unable to enumerate repository'}
    $process=[Diagnostics.Process]::new()
    $process.StartInfo=[Diagnostics.ProcessStartInfo]::new('git','cat-file --batch')
    $process.StartInfo.WorkingDirectory=$root
    $process.StartInfo.UseShellExecute=$false
    $process.StartInfo.RedirectStandardInput=$true
    $process.StartInfo.RedirectStandardOutput=$true
    $process.StartInfo.CreateNoWindow=$true
    if(!$process.Start()){throw 'git cat-file unavailable'}
    $findings=[Collections.Generic.List[string]]::new()
    $seen=0;$png=0;$assets=0;$meta=0;$checked=0
    $checks=[ordered]@{
        localPath='(?i)(?:[A-Z]:[\\/]+Users[\\/]+[^\\/\s\]\[]+|/home/[a-z0-9._-]+/|/Users/[\w-]+/)'
        secret='(?i)(?:-----BEGIN (?:OPENSSH |RSA |EC )?PRIVATE KEY-----|gh[pousr]_[a-z0-9]{28,}|github_pat_[a-z0-9_]{40,}|AKIA[A-Z0-9]{16}|Bearer\s+[a-zA-Z0-9._-]{24,})'
        privateHost='(?i)https?://(?:(?:10|192\.168|172\.(?:1[6-9]|2\d|3[01]))\.|[a-z0-9-]+\.local[:/])'
        userInfo='(?i)https?://[^\s/:@]{2,64}:[^\s/@]{2,96}@'
        sensitiveUrl='(?i)https?://[a-z0-9.-]+[:/][^ "<>\\]*[?&](?:username|password|token|key|auth)=[^ &"\\]{3,}'
        iptv='(?i)https?://[a-z0-9.-]+(?::\d+)?/(?:live|series|movie)/[^/$"{\s]+/[^/$"{\s]+/'
        storedCredential='(?i)"(?:username|password|access_token|api_key)"\s*:\s*"[^"\s]{4,}"'
        artifacts='(?i)\.(?:db|pfx|trconfig|trbackup|pem|key|dmp|mp4|mkv|dll|exe|7z|zip)$'
    }
    try {
        $stream=$process.StandardOutput.BaseStream
        foreach($row in $items){
            $id,$name=$row -split ' ',2
            $process.StandardInput.WriteLine($id)
            $process.StandardInput.Flush()
            $header=''
            while (($byte=$stream.ReadByte()) -ne 10) { if($byte -lt 0){throw 'Truncated object header'}; $header += [char]$byte }
            $hash,$type,$len=$header.Split(' ')
            if($hash -ne $id -or [long]$len -gt 33554432){throw 'Object requires separate review'}
            $buf=[byte[]]::new([int]$len)
            $stream.ReadExactly($buf)
            if($stream.ReadByte() -ne 10){throw 'Truncated body'}
            $checked++
            if($type -eq 'tree'){
                if([Text.Encoding]::UTF8.GetString($buf) -match '(?i)100[0-9]+ [^\x00]*\.(?:db|pfx|trconfig|trbackup|pem|key|dmp|mp4|mkv|m3u8?|dll|exe|7z|zip)\x00|40000 (Profiles?(?:-Design[0-9]+|[0-9]+)?|AETHER-Design[0-9]+|MigrationBackups)\x00'){throw 'Private file in tree'}
                continue
            }
            if($type -eq 'blob'){ $seen++ }else{$meta++}
            $text=[Text.Encoding]::UTF8.GetString($buf)
            if ($name -match '\.(png|ico)$') {
                $assets++
                if($name -match '\.png$'){
                    $png++
                    # Inspect actual PNG chunks. Compressed pixels or a signed provenance block
                    # can contain coincidental substrings matching a four-byte label.
                    if($buf.Length -lt 20 -or [BitConverter]::ToString($buf,0,8) -ne '89-50-4E-47-0D-0A-1A-0A'){throw 'Invalid PNG'}
                    for($offset=8; $offset -lt $buf.Length; $offset+=12+$count){
                        $count=[Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($buf,$offset))
                        if($count -lt 0 -or $offset+12+$count -gt $buf.Length){throw 'Invalid PNG chunk'}
                        $tag=[Text.Encoding]::ASCII.GetString($buf,$offset+4,4)
                        if($tag -cin @('eXIf','iTXt','tEXt','zTXt')){$findings.Add("png-metadata $id $name")}
                        if($tag -ceq 'caBX' -and ($name -ne 'tests/Atlas.png' -or $id -ne '6e0e8f3764ec162b98c8522cc889ca637aeb1d85')){throw 'Unreviewed provenance'}
                    }
                    if($tag -cne 'IEND'){throw 'Incomplete PNG'}
                }
                $text=[Text.Encoding]::ASCII.GetString($buf)
            }
            foreach($test in $checks.Keys){
                $value=if($test -eq 'artifacts'){ $name }else{$text}
                if($value -match $checks[$test]){ $findings.Add("$test $id $name") }
            }
        }
        $process.StandardInput.Close()
        $process.WaitForExit()
        if($process.ExitCode -ne 0){throw 'git cat-file failed'}
    } finally { $process.Dispose() }
    $report=@("objects=$checked blobs=$seen metadata=$meta assets=$assets png=$png candidates=$($findings.Count)")+$findings.ToArray()
    if($OutFile){$report | Set-Content -LiteralPath $OutFile -Encoding utf8NoBOM}
    $report[0]
    $reviewed=@(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'reviewed-fixtures.txt'))
    $unexpected=@($findings|Where-Object {$_ -cnotin $reviewed})
    if($unexpected.Count){throw "Unreviewed sensitive objects $($unexpected.Count)"}
}finally{Pop-Location}

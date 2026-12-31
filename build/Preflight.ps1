param([switch]$Full)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/Privacy.ps1"
Assert-AetherSource -Full:$Full
if($Full){ & "$PSScriptRoot/InspectHistory.ps1" }
'OK reviewed source inputs'

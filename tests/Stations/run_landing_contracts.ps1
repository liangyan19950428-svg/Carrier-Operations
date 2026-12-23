param(
    [string]$GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta',
    [string]$ModDll = (Join-Path $PSScriptRoot '..\..\work\workshop-0123\build\CarrierOperations.dll')
)
$ErrorActionPreference = 'Stop'
$testRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\work\workshop-0123\landing-tests'))
[void][IO.Directory]::CreateDirectory($testRoot)
$managed = (Resolve-Path -LiteralPath (Join-Path $GamePath 'TerraInvicta_Data\Managed')).Path
$ModDll = (Resolve-Path -LiteralPath $ModDll).Path
$executable = Join-Path $testRoot 'LandingReserveContracts.exe'
$references = @('Assembly-CSharp.dll','UnityModManager\0Harmony.dll','netstandard.dll','UnityEngine.CoreModule.dll','UnityEngine.UI.dll') |
    ForEach-Object { '/reference:' + (Join-Path $managed $_) }
$source = Join-Path $PSScriptRoot 'LandingReserveContracts.cs'
# The installed Harmony build's IL reader targets .NET Framework, not CoreCLR.
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /optimize+ /warnaserror+ /langversion:5 "/out:$executable" @references $source
if ($LASTEXITCODE -ne 0) { throw 'Landing contract test compilation failed' }
$result = & $executable $managed $ModDll
$passed = $LASTEXITCODE -eq 0
$report = [ordered]@{
    passed = $passed
    modSHA256 = (Get-FileHash -LiteralPath $ModDll).Hash
    gameSHA256 = (Get-FileHash -LiteralPath (Join-Path $managed 'Assembly-CSharp.dll')).Hash
    harmonySHA256 = (Get-FileHash -LiteralPath (Join-Path $managed 'UnityModManager\0Harmony.dll')).Hash
    scope = 'Offline Harmony IL reader and mod transpiler, disabled reserve helper, designer delegate binding. No runtime hooks, Unity UI, campaign or save access.'
    results = @($result)
}
$report | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $testRoot 'landing-contracts.json') -Encoding utf8
$result
if (-not $passed) { throw 'Landing contract tests failed' }

param([string]$OutputDirectory = (Join-Path $PSScriptRoot '..\..\work\build-airports-0100'))
$ErrorActionPreference = 'Stop'
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$cecil = Join-Path (Split-Path $project -Parent) '90-Shared-Tools\work\engine\ilspycmd\tools\net8.0\any\Mono.Cecil.dll'
$game = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta\TerraInvicta_Data\Managed\Assembly-CSharp.dll'
# Metadata-only inspection: no game or generated test/mod assembly is loaded.
Add-Type -LiteralPath $cecil
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($game)
$combat = $assembly.MainModule.Types | Where-Object FullName -eq 'PavonisInteractive.TerraInvicta.TISpaceCombatState'
if ($null -eq $combat) { throw 'Combat metadata missing.' }
$checks = [Collections.Generic.List[object]]::new()
function Check([string]$Name, [bool]$Passed) {
    $checks.Add([pscustomobject]@{name=$Name;passed=$Passed})
}
function Calls([string]$MethodName, [string]$CallName) {
    $method = $combat.Methods | Where-Object Name -eq $MethodName
    return @($method.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq $CallName })
}
$winner = @(Calls 'EndCombatForStrategyGame' 'SetWinnerAndLoser')
$debris = @(Calls 'RecordShipDestroyed' 'DestroyedAssetsChange')
$spawn = @(Calls 'SetRequiresBidding' 'CreateFighterGameStates')
$cache = @(Calls 'SetRequiresBidding' 'CacheCombatValues')
$record = $combat.Methods | Where-Object Name -eq 'RecordShipDestroyed'
Check 'accepted strategy settlement has one winner anchor' ($winner.Count -eq 1)
Check 'destroyed ship has one native debris increment' ($debris.Count -eq 1)
Check 'debris call accepts orbit instance and signed integer' ($debris.Count -eq 1 -and $debris[0].Operand.HasThis -and $debris[0].Operand.Parameters.Count -eq 1 -and $debris[0].Operand.Parameters[0].ParameterType.FullName -eq 'System.Int32')
Check 'ldarg1 is exactly destroyed ship on instance recorder' ($record.HasThis -and $record.Parameters[0].ParameterType.FullName -eq 'PavonisInteractive.TerraInvicta.TISpaceShipState')
Check 'native fighters created once before cache and pursuit bidding' ($spawn.Count -eq 1 -and $cache.Count -eq 1 -and $spawn[0].Offset -lt $cache[0].Offset)
Check 'native combat occurrence private setter exists' (@($combat.Methods | Where-Object Name -eq 'set_combatOccurs').Count -eq 1)
$cacheBodies = @($combat.Methods | Where-Object { $_.Name -eq 'CacheCombatValues' -or $_.Name.StartsWith('<CacheCombatValues>') })
$cacheCalls = @($cacheBodies | ForEach-Object { $_.Body.Instructions } | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq 'Add' -and $_.Operand.DeclaringType.FullName -like '*Dictionary*SpaceShipState*' })
Check 'native ship data cache delegate adds delta-v entries' ($cacheCalls.Count -eq 1)
$ship = $assembly.MainModule.Types | Where-Object FullName -eq 'PavonisInteractive.TerraInvicta.TISpaceShipState'
$destroy = $ship.Methods | Where-Object Name -eq 'DestroyShip'
Check 'ordinary ship teardown does not record combat destruction' (@($destroy.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq 'RecordShipDestroyed' }).Count -eq 0)
$result = [ordered]@{scope='Installed assembly metadata only. Does not execute Harmony, Unity, game, mod or generated tests.';assemblySHA256=(Get-FileHash -LiteralPath $game -Algorithm SHA256).Hash;checks=$checks.ToArray();passed=@($checks | Where-Object passed).Count;total=$checks.Count}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$result | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'raid-native-anchors.json') -Encoding UTF8
$assembly.Dispose()
if ($result.passed -ne $result.total) { throw 'Airport raid native anchor audit failed.' }
Write-Output "$($result.passed)/$($result.total) native metadata checks passed."

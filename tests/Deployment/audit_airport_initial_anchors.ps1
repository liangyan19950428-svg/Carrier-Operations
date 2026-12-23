param([string]$OutputDirectory = (Join-Path $PSScriptRoot '..\..\work\airport-start-fix-0102'))
$ErrorActionPreference = 'Stop'
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$cecil = Join-Path (Split-Path $project -Parent) '90-Shared-Tools\work\engine\ilspycmd\tools\net8.0\any\Mono.Cecil.dll'
$game = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta\TerraInvicta_Data\Managed\Assembly-CSharp.dll'
# Read IL metadata only; never execute the game, mod, Harmony, or Unity here.
Add-Type -LiteralPath $cecil
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($game)
$checks = [Collections.Generic.List[object]]::new()
function Check([string]$Name, [bool]$Passed) { $checks.Add([pscustomobject]@{name=$Name;passed=$Passed}) }
function FindAuditType([string]$Name) { return $assembly.MainModule.Types | Where-Object FullName -eq $Name }
function Method($Type, [string]$Name) {
    $methods = @($Type.Methods | Where-Object Name -eq $Name)
    if ($methods.Count -ne 1) { throw "Expected one method: $($Type.FullName).$Name" }
    return $methods[0]
}
function Calls($Method, [string]$Name) {
    return @($Method.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq $Name })
}
function FieldReads($Method, [string]$Name) {
    return @($Method.Body.Instructions | Where-Object { $_.OpCode.Name -eq 'ldfld' -and $_.Operand.Name -eq $Name })
}
$manager = FindAuditType 'PavonisInteractive.TerraInvicta.SpaceCombatManager'
$combat = FindAuditType 'PavonisInteractive.TerraInvicta.TISpaceCombatState'
$camera = FindAuditType 'PavonisInteractive.TerraInvicta.SpaceCombat.SpaceCombatCameraController'
$init = Method $manager 'Initialize'
$create = Method $manager 'CreateShip'
$reinforce = Method $manager 'TryReinforceFleet'
$view = Method (FindAuditType 'ViewControl') 'GotoView'
$cameraInit = Method $camera 'InitializeCamera'
$reject = Method $manager 'AutoresolveRejected'
$apply = Method $combat 'ApplySimulatedCombat'
$simulated = FindAuditType 'PavonisInteractive.TerraInvicta.SimulatedCombat'
$simulatedShip = $simulated.NestedTypes | Where-Object Name -eq 'SimulatedShip'
$copyCtor = @($simulatedShip.Methods | Where-Object { $_.Name -eq '.ctor' -and $_.Parameters.Count -eq 2 -and $_.Parameters[1].ParameterType.Name -eq 'TISpaceShipState' })
Check 'native camera reads the first active ship of a fleet' (@($cameraInit.Body.Instructions | Where-Object {
    $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq 'get_Item' -and
    $_.Operand.DeclaringType.FullName -like '*List*CombatShipController*' -and $_.Previous.OpCode.Name -eq 'ldc.i4.0'
}).Count -eq 2)
$initializeCall = @(Calls $view 'Initialize' | Where-Object { $_.Operand.DeclaringType.FullName -eq $manager.FullName })
Check 'strategy view initializes manager before enabling combat camera scene' ($initializeCall.Count -eq 1 -and
    $initializeCall[0].Next.OpCode.Name -eq 'ldarg.0' -and $initializeCall[0].Next.Next.Operand.Name -eq 'spaceCombat' -and
    $initializeCall[0].Next.Next.Next.OpCode.Name -eq 'ldc.i4.1' -and $initializeCall[0].Next.Next.Next.Next.Operand.Name -eq 'set_enabled')
$createInitial = @(Calls $init 'CreateShip')
$formation = @(Calls $init 'TurnOnFormationSelectionMode')
Check 'initial ship controllers are created before formation selection' ($createInitial.Count -eq 1 -and $formation.Count -eq 1 -and $createInitial[0].Offset -lt $formation[0].Offset)
Check 'native initial setup reads maxShipsInCombat and sorts ships for reserves' (@($init.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.FieldReference] -and $_.Operand.Name -eq 'maxShipsInCombat' }).Count -gt 0 -and @(Calls $init 'Sort').Count -gt 0)
Check 'native CreateShip returns initialized combat controller' ($create.ReturnType.Name -eq 'CombatShipController' -and @(Calls $create 'Initialize' | Where-Object { $_.Operand.DeclaringType.Name -eq 'CombatShipController' }).Count -eq 1)
Check 'native CreateShip publishes both ship lists and lookup' (@(FieldReads $create 'ships').Count -gt 0 -and @(FieldReads $create 'activeShips').Count -gt 0 -and @(FieldReads $create 'combatantLookup').Count -gt 0)
Check 'native reinforcement enters through same CreateShip once' (@(Calls $reinforce 'CreateShip').Count -eq 1)
Check 'native reinforcement configures its own AI and removes reserve entries' (@(Calls $reinforce 'DivideShipsIntoSquadronsAndConfigureAI').Count -eq 1 -and @(Calls $reinforce 'RemoveAt').Count -eq 1)
Check 'rejected simulation starts tactical combat without applying losses' (@(Calls $reject 'StartCombat').Count -eq 1 -and @(Calls $reject 'ApplySimulatedCombat').Count -eq 0 -and @(Calls $reject 'BecomeCopyOf').Count -eq 0)
Check 'simulation constructs separate ship copy' ($copyCtor.Count -eq 1 -and @(Calls $copyCtor[0] 'CreateDummyShip').Count -eq 1 -and @(Calls $copyCtor[0] 'BecomeCopyOf').Count -eq 1)
if ($copyCtor.Count -eq 1) {
    $copy = @(Calls $copyCtor[0] 'BecomeCopyOf')[0]
    Check 'simulation copies real ship into dummy, not reverse' ($copy.Previous.OpCode.Name -eq 'ldarg.2' -and $copy.Previous.Previous.OpCode.Name -eq 'ldfld' -and $copy.Previous.Previous.Operand.Name -eq 'CopyShip')
}
$applyCopy = @(Calls $apply 'BecomeCopyOf')
Check 'accepted simulation applies copy back to original ship' ($applyCopy.Count -eq 1 -and $applyCopy[0].Previous.Operand.Name -eq 'CopyShip' -and $applyCopy[0].Previous.Previous.Previous.Previous.Operand.Name -eq 'OriginalShip')
Check 'native accepted simulation performs final strategy settlement' (@(Calls $apply 'EndCombatForStrategyGame').Count -eq 1)
$result = [ordered]@{scope='Metadata-only contracts for initial airport deployment. Not in-game execution.';gameAssemblySHA256=(Get-FileHash -LiteralPath $game -Algorithm SHA256).Hash;checks=$checks.ToArray();passed=@($checks | Where-Object passed).Count;total=$checks.Count}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$result | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'airport-initial-native-anchors.json') -Encoding UTF8
$assembly.Dispose()
$checks | Where-Object { -not $_.passed } | ForEach-Object { Write-Output ('FAILED: ' + $_.name) }
if ($result.passed -ne $result.total) { throw "Airport initial native audit failed: $($result.passed)/$($result.total)" }
Write-Output "$($result.passed)/$($result.total) airport initial deployment native checks passed."

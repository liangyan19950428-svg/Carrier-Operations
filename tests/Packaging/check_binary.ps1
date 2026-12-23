#requires -Version 7.0
<#
.SYNOPSIS
  Resolve managed references and inspect the native Harmony targets for a Workshop build.
.EXAMPLE
  pwsh -File .\tests\Packaging\check_binary.ps1 -ModDll .\build\workshop\CarrierOperations.dll
.NOTES
  Only Cecil reads the game and mod. No Unity process, game code or Harmony patch is run.
  Dynamic selectors and transpiler patterns below mirror the source and should be updated
  with those patches. This cannot detect changes introduced at runtime by other mods.
#>
param(
    [string]$ModDll,
    [string]$Managed = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta\TerraInvicta_Data\Managed',
    [string]$Cecil,
    [string]$Report = (Join-Path $PSScriptRoot '..\..\work\workshop-0123\binary-audit.json')
)
$ErrorActionPreference = 'Stop'
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
if (-not $Cecil) {
    $Cecil = Join-Path (Split-Path $project -Parent) '90-Shared-Tools\work\engine\ilspycmd\tools\net8.0\any\Mono.Cecil.dll'
}
if (-not $ModDll) {
    $paths = @(
        (Join-Path $project 'build\workshop\CarrierOperations.dll'),
        (Join-Path $project 'work\workshop-0123\build\CarrierOperations.dll')
    )
    $ModDll = Get-Item -LiteralPath $paths -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1 -ExpandProperty FullName
    if (-not $ModDll) { throw 'No Workshop binary found. Run .\Build.ps1 -Workshop or specify -ModDll.' }
}
$Managed = (Resolve-Path -LiteralPath $Managed).Path
$Cecil = (Resolve-Path -LiteralPath $Cecil).Path
$Report = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Report)
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $Report))
[void][System.Reflection.Assembly]::LoadFrom($Cecil)
$resolver = [Mono.Cecil.DefaultAssemblyResolver]::new()
$resolver.AddSearchDirectory($Managed)
$resolver.AddSearchDirectory("$Managed\UnityModManager")
$options = [Mono.Cecil.ReaderParameters]::new()
$options.AssemblyResolver = $resolver
$options.InMemory = $true
$ModDll = (Resolve-Path -LiteralPath $ModDll).Path
$mod = [Mono.Cecil.ModuleDefinition]::ReadModule($ModDll,$options)
$gameDll = Join-Path $Managed 'Assembly-CSharp.dll'
$game = [Mono.Cecil.ModuleDefinition]::ReadModule($gameDll,$options)
$failed = [Collections.Generic.List[string]]::new()
$missing = [Collections.Generic.List[object]]::new()

# Resolve metadata tokens even when the affected method is called only inside a hidden branch.
$refs = @($mod.GetMemberReferences())
foreach ($ref in $refs) {
    try {
        if ($null -ne $ref.Resolve()) { continue }
        $owner = $ref.DeclaringType.Resolve()
        $available = @(($owner.Methods | Where-Object Name -ceq $ref.Name) | ForEach-Object FullName)
        $missing.Add([ordered]@{ signature = $ref.FullName; scope = $ref.DeclaringType.Scope.Name; alternatives = $available })
        $failed.Add("direct reference: " + $ref.FullName)
    } catch { $failed.Add("unresolved: " + $ref.FullName + " / " + $_.Exception.Message) }
}
$types = @($mod.GetTypeReferences())
foreach ($ref in $types) {
    try { if (-not $ref.Resolve()) { $failed.Add("type " + $ref.FullName) } }
    catch { $failed.Add("type: " + $ref.FullName + " / " + $_.Exception.Message) }
}

$index = @{}
foreach ($type in $game.GetTypes()) { if (!$index.ContainsKey($type.Name)) { $index[$type.Name] = $type } }
# These 21 dynamic TargetMethod(s) selectors correspond to the CO code, checked statically.
# "^" admits all overloads. Other method names require a single target after signature filtering.
$dynamic = @{
    AircraftTemplateTankSize = 'TISpaceShipTemplate:get_propellantMass_tons singlePropellantTankCost propellantTanksBuildCost(TIFactionState) GetIdealPropellentTankCount(Single,Single&,Single,Single)'
    AircraftDamagedTankSize = 'TISpaceShipState:ApplyInternalDamage ApplyInternalRadiationDamage'
    BareNativeCombatSnapshot = 'TISpaceCombatState:InitializeCombat CacheCombatValues'
    MeasureAircraftExitBeforeInitialPath = 'CombatShipController:InitializeWaypoints(GameStateID)'
    AircraftInitialHeadingPatch = 'WaypointNavigationController:InitializeWaypointCollections'
    AircraftOrdinaryAutodesignScope = 'TIFactionState:DesignShip DesignAlienShip'
    AircraftSingleEngineControls = 'ShipModuleDragDestination:OnIncreasePressed OnDecreasePressed OnAmountChanged'
    AircraftWaypointUIInputScope = 'WaypointController:HandleMovementInput HandleRotationInput HandleResetInput'
    AircraftManualWaypointTakesControl = 'AdjustableWaypoint:^ProposePlacement ^AdjustRotation ^ResetCurrentWaypointSequence'
    AircraftNavigationConstruction = 'WaypointNavigationController:.ctor(String,Int32,Vector3,Vector3,TIDateTime,WaypointSharedData,TISpaceShipState,Vector3,Camera,CombatShipController)'
    AircraftNativeNavigationIntervals = 'WaypointNavigationController:FullSpeedAhead BurnAlongCurrentVelocity InterceptCourse MatchVelocity MatchRelativeTrajectory'
    AircraftNativeDefensiveIntervals = 'CombatShipController:TryAssignDefensivePosition FilterForImminentImpactThreats'
    HangarImportGuardPatch = 'FleetsScreenController:LoadExistingShipTemplate RefitExistingShipTemplate'
    CarrierActualPayloadMass = 'TISpaceShipState:get_dryMass_kg get_wetMass_kg get_dryMass_tons get_wetMass_tons'
    CarrierHumanMountPatch = @('BattleshipController:SlotToWeaponMountIndex','DreadnoughtController:SlotToWeaponMountIndex','TitanController:SlotToWeaponMountIndex','AlienMothershipController:SlotToWeaponMountIndex')
    CarrierDesignSchematicOverlays = 'CombatantListItemController:SetDriveImage(TISpaceShipTemplate,Image) SetRadiatorImage(TISpaceShipTemplate,Image)'
    CarrierStateSchematicOverlays = 'CombatantListItemController:SetDriveImage(TISpaceShipState,Image) SetRadiatorImage(TISpaceShipState,Image) SetRadiatorImageOn(TISpaceShipState,Image) SetRadiatorImageOff(TISpaceShipState,Image)'
    CarrierCombatDetailSchematicScope = 'SpaceCombatCanvasController:SetSelectedShipPanel() SetSelectedShipRadiators()'
    GroundAirportProspectivePower = 'TIHabModuleTemplate:^ProspectivePower'
    GroundAirportLaunchScope = 'LaunchFromSurfaceOperation:^ActorCanPerformOperation ^GetPossibleTargets ^ExecuteOperation'
    AviationResearchPriorities = 'AIEvaluators:^ScoreTech'
}

function Get-DynamicTargets($patch) {
    $specs = $dynamic[$patch.Name]
    if (!$specs) {
        $failed.Add('Unknown TargetMethod(s) selector: ' + $patch.Name)
        return
    }
    foreach ($spec in $specs) {
        $class,$names = $spec.Split(':')
        foreach ($name in $names.Split(' ')) {
            $all = $name.StartsWith('^')
            $raw = $name.TrimStart('^').Split('(')
            $cand = @($index[$class].Methods | Where-Object Name -ceq $raw[0])
            if ($raw.Length -gt 1) {
                $filter = $raw[1].TrimEnd(')')
                $cand = @($cand | Where-Object { ($_.Parameters.ParameterType.Name -join ',') -ceq $filter })
            }
            if ($class -eq 'AIEvaluators') { $cand = @($cand | Where-Object { $_.ReturnType.Name -ceq 'Single' }) }
            if ($class -in 'TIHabModuleTemplate','AdjustableWaypoint','LaunchFromSurfaceOperation') { $cand = @($cand | Where-Object IsPublic) }
            if ($cand.Count -eq 0 -or (!$all -and $cand.Count -gt 1)) { $failed.Add("Dynamic target $class.$name count " + $cand.Count) }
            $cand
        }
    }
}

function Test-Assignable([object]$actualType,[object]$expectedType) {
    if (!$actualType -or !$expectedType) { return $false }
    $expectedName = $expectedType.FullName.TrimEnd('&')
    if ($expectedName -eq 'System.Object' -or $expectedName -ceq $actualType.FullName.TrimEnd('&')) { return $true }
    $t = $actualType.Resolve()
    if ($t.IsEnum -and ($t.Fields | Where-Object Name -ceq 'value__').FieldType.FullName -ceq $expectedName) { return $true }
    while ($t) {
        if ($t.FullName -ceq $expectedName -or $t.Interfaces.InterfaceType.FullName -ccontains $expectedName) { return $true }
        if (!$t.BaseType) { break }
        $t = $t.BaseType.Resolve()
    }
    return $false
}

# Check names and types of injected parameters and fields, including inherited fields.
$bindings = 0
$targets = [Collections.Generic.List[string]]::new()
$anchors = [Collections.Generic.List[object]]::new()
$dynamicCount = 0
$patches = @($mod.GetTypes() | Where-Object { $_.CustomAttributes.AttributeType.FullName -contains 'HarmonyLib.HarmonyPatch' })
if ($mod.Assembly.Name.Name -cne 'CarrierOperations' -or !$patches.Count) {
    throw "Expected a CarrierOperations Workshop assembly containing Harmony patch declarations: $ModDll"
}
foreach ($patch in $patches) {
    $attribute = $patch.CustomAttributes | Where-Object { $_.AttributeType.FullName -eq 'HarmonyLib.HarmonyPatch' }
    $params = $attribute.ConstructorArguments
    if ($params.Count -eq 0) {
        $originals = @(Get-DynamicTargets $patch)
        $dynamicCount++
    } else {
        $declaring = $params[0].Value.Resolve()
        $name = $params[1].Value
        if ($params.Count -gt 2 -and $params[2].Type.Name -eq 'MethodType' -and $params[2].Value -eq 1) { $name = "get_$name" }
        $originals = @($declaring.Methods | Where-Object Name -ceq $name)
        if ($params.Count -gt 2 -and $params[2].Type.Name -eq 'Type[]') {
            $sig = $params[2].Value.Value.FullName -join ','
            $originals = @($originals | Where-Object { ($_.Parameters.ParameterType.FullName -join ',') -ceq $sig })
        }
        if ($originals.Count -ne 1) { $failed.Add("Declared target " + $declaring.FullName + ".$name count " + $originals.Count) }
    }
    foreach ($original in $originals) {
        $targets.Add($original.FullName)
        foreach ($method in ($patch.Methods | Where-Object { $_.Name -in 'Prefix','Postfix','Finalizer' })) {
            foreach ($parameter in $method.Parameters) {
                $label = $parameter.Name
                $actual = $null
                if ($label -ceq '__instance') { if (!$original.IsStatic) { $actual = $original.DeclaringType } }
                elseif ($label -ceq '__result') { $actual = $original.ReturnType }
                elseif ($label -in '__args','__exception','__state','__originalMethod') { continue }
                elseif ($label.StartsWith('___')) {
                    $owner = $original.DeclaringType
                    while ($owner) {
                        $actual = ($owner.Fields | Where-Object Name -ceq $label.Substring(3)).FieldType
                        if ($actual -or !$owner.BaseType) { break }
                        $owner = $owner.BaseType.Resolve()
                    }
                } elseif ($label -match '^__(\d+)$') { $actual = $original.Parameters[[int]$Matches[1]].ParameterType }
                else { $actual = ($original.Parameters | Where-Object Name -ceq $label).ParameterType }
                $bindings++
                if (!(Test-Assignable $actual $parameter.ParameterType)) {
                    $failed.Add('Binding ' + $patch.Name + '.' + $method.Name + " -> " + $original.FullName + " : $label expects " + $parameter.ParameterType.FullName + " found " + $actual.FullName)
                }
            }
        }

        # Compare the original instruction counts expected by each CO transpiler.
        if ($patch.Methods.Name -notcontains 'Transpiler') { continue }
        $checks = @()
        switch ($original.Name) {
            'GetPossibleTargets' {
                if ($patch.Name -cne 'GroundAirportLandingReserve' -or $original.DeclaringType.Name -cne 'LandOnSurfaceOperation') {
                    $failed.Add('Unknown IL requirement: ' + $original.FullName)
                    continue
                }
                # Only the launch reserve needs to change. Do not require a specific AllowsResupply overload.
                $checks = @('TIHabSiteState::latitude=1','TIOrbitState::DeltaVToReachFromSurface_kps(System.Single,System.Double)=1')
            }
            'UpdatePropulsionValues' { $checks = @('TISpaceShipTemplate::get_wetMass_kg=2','TISpaceShipTemplate::get_wetMass_tons=1','TISpaceShipTemplate::dryMass_tons=1') }
            'GetPreferredPropellantTankCost' { $checks = 'TISpaceShipTemplate::singlePropellantTankCost=1' }
            'RecordShipDestroyed' { $checks = 'TIOrbitState::DestroyedAssetsChange=1' }
            'EndCombatForStrategyGame' { $checks = 'TISpaceCombatState::SetWinnerAndLoser=1' }
            'HandlePrecombat' { $checks = 'TIHabState::ActiveCombatModules=1' }
            'UpdateConstructionManager' { $checks = 'TIFactionState::shipDesigns=1' }
            'InitializeWaypointCollections' { $checks = 'Quaternion::LookRotation(UnityEngine.Vector3)=1' }
            'MatchVelocity' { $checks = 'SpaceCombatManager::waypointTimeDelta=4' }
            'MatchRelativeTrajectory' { $checks = 'SpaceCombatManager::waypointTimeDelta=5' }
            default {
                if ($patch.Name -eq 'AircraftTemplateTankSize') { $checks = 'float:100=1' }
                elseif ($patch.Name -eq 'AircraftDamagedTankSize') { $checks = 'float:-100=1' }
                elseif ($patch.Name -in 'AircraftNavigationConstruction','AircraftNativeNavigationIntervals','AircraftNativeDefensiveIntervals') { $checks = 'SpaceCombatManager::waypointTimeDelta=1' }
                else { $failed.Add('Unknown IL requirement: ' + $original.FullName) }
            }
        }
        foreach ($check in $checks) {
            $anchor,$expected = $check.Split('=')
            $count = 0
            foreach ($ins in $original.Body.Instructions) {
                if ($anchor.StartsWith('float:')) {
                    if ($ins.OpCode.Name -ceq 'ldc.r4' -and $ins.Operand -eq [single]$anchor.Substring(6)) { $count++ }
                }
                elseif ($ins.OpCode.Name -in 'call','callvirt','ldfld') {
                    $member = $ins.Operand.DeclaringType.Name + '::' + $ins.Operand.Name
                    if ($anchor.Contains('(')) { $member += '(' + ($ins.Operand.Parameters.ParameterType.FullName -join ',') + ')' }
                    if ($member -ceq $anchor) { $count++ }
                }
            }
            $anchors.Add([ordered]@{ method = $original.FullName; anchor = $anchor; expected = [int]$expected; found = $count })
            if ($count -ne [int]$expected) { $failed.Add("IL anchor " + $original.FullName + " $anchor expected = $expected found = $count") }
        }
    }
}

$result = [ordered]@{
    scope = 'Mono.Cecil static metadata resolution + CO Harmony selectors, parameter/field bindings and native IL anchor checks. Does not execute game code or apply Harmony, inspect other mods or validate every runtime reflection call.'
    gameSha256 = (Get-FileHash -LiteralPath $gameDll).Hash
    mod = $ModDll
    modSha256 = (Get-FileHash -LiteralPath $ModDll).Hash
    typeRefs = $types.Length
    memberRefs = $refs.Length
    gameMemberRefs = @($refs | Where-Object { $_.DeclaringType.Scope.Name -eq 'Assembly-CSharp' }).Count
    gameTypeRefs = @($types | Where-Object { $_.Scope.Name -eq 'Assembly-CSharp' }).Count
    directFailures = $missing
    patchClasses = $patches.Count
    dynamicClasses = $dynamicCount
    patchBindings = $bindings
    patchTargets = $targets.Count
    uniqueTargets = @($targets | Sort-Object -Unique).Count
    transpilerChecks = $anchors.Count
    failures = $failed
    passed = $failed.Count -eq 0
}
$result | ConvertTo-Json -Depth 5
$result.anchors = $anchors
$result.targetSignatures = $targets
$result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $Report -Encoding utf8
$mod.Dispose()
$game.Dispose()
$resolver.Dispose()
if ($failed.Count -gt 0) { throw "Binary audit found $($failed.Count) issue(s). See $Report" }


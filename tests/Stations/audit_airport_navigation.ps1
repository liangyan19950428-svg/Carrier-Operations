param([string]$OutputDirectory = (Join-Path $PSScriptRoot '..\..\work\airport-navigation-copy-0103'))
$ErrorActionPreference = 'Stop'
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$cecil = Join-Path (Split-Path $project -Parent) '90-Shared-Tools\work\engine\ilspycmd\tools\net8.0\any\Mono.Cecil.dll'
$game = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta\TerraInvicta_Data\Managed\Assembly-CSharp.dll'
# Inspect the installed native navigation contract without running game code.
Add-Type -LiteralPath $cecil
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($game)
$type = $assembly.MainModule.Types | Where-Object FullName -eq 'PavonisInteractive.TerraInvicta.HabitatsScreenController'
$checks = [Collections.Generic.List[object]]::new()
function Check([string]$Name, [bool]$Passed) { $checks.Add([pscustomobject]@{name=$Name;passed=$Passed}) }
function Method([string]$Name) {
    $methods = @($type.Methods | Where-Object Name -eq $Name)
    if ($methods.Count -ne 1) { throw "Expected one native method: $Name" }
    return $methods[0]
}
function Calls($Method, [string]$Name) {
    return @($Method.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq $Name })
}
$select = Method 'SelectHabFromMenu'
$open = Method 'OnClickHabManage'
$manage = Method 'ManageHab'
$preview = Method 'PreviewHab'
$display = Method 'UpdateHabPreviewDisplay'
$refresh = Method 'RefreshManagementView'
Check 'navigation accepts a real hab through public API' ($select.IsPublic -and $select.Parameters.Count -eq 1 -and $select.Parameters[0].ParameterType.Name -eq 'TIHabState')
$selectedStore = @($select.Body.Instructions | Where-Object { $_.OpCode.Name -eq 'stfld' -and $_.Operand.Name -eq 'habToDisplay' })
Check 'selection updates actual native hab before refreshing its preview' ($selectedStore.Count -eq 1 -and @(Calls $select 'PreviewHab' | Where-Object { $_.Offset -gt $selectedStore[0].Offset }).Count -eq 1)
Check 'native selection refreshes the highlight' (@(Calls $select 'HighlightSelectedHab').Count -eq 1)
Check 'public management action clears old station and base module selections' ($open.IsPublic -and @($open.Body.Instructions | Where-Object { $_.OpCode.Name -eq 'stfld' -and $_.Operand.Name -in @('selectedStationModule','selectedBaseModule') }).Count -eq 2)
Check 'public action enters management view' (@(Calls $open 'ManageHab').Count -eq 1)
Check 'management refreshes layout and module controls' (@(Calls $manage 'SetToManagementView').Count -eq 1 -and @(Calls $manage 'RefreshManagementView').Count -eq 1)
Check 'preview refreshes displayed hab' (@(Calls $preview 'UpdateHabPreviewDisplay').Count -eq 1)
Check 'display supports both orbital station and surface base' (@(Calls $display 'PreviewStation').Count -eq 1 -and @(Calls $display 'PreviewBase').Count -eq 1)
Check 'management rebuilds selected hab summary and available modules' (@(Calls $refresh 'BuildHabSummary').Count -eq 1 -and @(Calls $refresh 'UpdateModuleList').Count -eq 1)
$sourcePath = Join-Path $project 'src\Runtime\Stations\StationHangarUi.cs'
$source = Get-Content -LiteralPath $sourcePath -Raw
$move = $source.Substring($source.IndexOf('private void Move('), $source.IndexOf('private void Draw(') - $source.IndexOf('private void Move('))
Check 'old quote and payment disabled before native navigation' ($move.IndexOf('accepted = null; confirm.interactable = false;') -lt $move.IndexOf('controller.SelectHabFromMenu(destination);'))
Check 'destination revalidated after navigation before keeping window open' ($move.Contains('controller.habToDisplay != destination || OwnedModules(destination).Count == 0') -and $move.IndexOf('controller.OnClickHabManage();') -lt $move.IndexOf('viewedHab = destination;'))
Check 'airport cycle excludes enemy habs and modules' ($source.Contains('hab.faction != player') -and $source.Contains('m.ref_faction == player'))
Check 'single airport disables navigation' ($source.Contains('previousAirport.interactable = nextAirport.interactable = airports.Count > 1;'))
$stationPath = Join-Path $project 'src\Runtime\Stations\StationHangars.cs'
$station = Get-Content -LiteralPath $stationPath -Raw
Check 'payment retains module identity and refreshed quote checks' ($source.Contains('accepted.ModuleId == module.ID.ToString()') -and $station.Contains('current.ModuleId != accepted.ModuleId') -and $station.Contains('current.Fingerprint != accepted.Fingerprint'))
$result = [ordered]@{scope='Installed game IL and source contracts only. No in-game UI test or game/mod code execution.';gameAssemblySHA256=(Get-FileHash -LiteralPath $game -Algorithm SHA256).Hash;checks=$checks.ToArray();passed=@($checks | Where-Object passed).Count;total=$checks.Count;sourceSHA256=(Get-FileHash -LiteralPath $sourcePath -Algorithm SHA256).Hash}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$result | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'navigation-audit.json') -Encoding UTF8
$assembly.Dispose()
$checks | Where-Object { -not $_.passed } | ForEach-Object { Write-Output ('FAILED: ' + $_.name) }
if ($result.passed -ne $result.total) { throw "Airport navigation audit failed: $($result.passed)/$($result.total)" }
Write-Output "$($result.passed)/$($result.total) airport navigation checks passed."

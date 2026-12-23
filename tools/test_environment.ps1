param(
    [ValidateSet('Install','Restore')][string]$Mode = 'Install',
    [string]$SessionPath = '',
    [string]$Version = '0.7.1',
    [string]$GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta',
    [string]$SavePath = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'My Games\TerraInvicta\Saves')
)
$ErrorActionPreference = 'Stop'
$projectPath = Split-Path $PSScriptRoot -Parent
$setupPath = Join-Path $projectPath 'work\test-setup'
$enabledPath = Join-Path $GamePath 'Mods\Enabled'
$disabledPath = Join-Path $GamePath 'Mods\Disabled'
$paramsPath = Join-Path $GamePath 'TerraInvicta_Data\Managed\UnityModManager\Params.xml'
$modName = 'Carrier Operations Integration Preview'
if (Get-Process -Name 'TerraInvicta' -ErrorAction SilentlyContinue) {
    throw 'Close Terra Invicta before changing the test environment.'
}
function Assert-ChildPath([string]$Child, [string]$Parent) {
    $resolvedChild = [IO.Path]::GetFullPath($Child)
    $resolvedParent = [IO.Path]::GetFullPath($Parent).TrimEnd('\') + '\'
    if (-not $resolvedChild.StartsWith($resolvedParent, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path outside expected directory: $resolvedChild"
    }
    if ($resolvedChild.TrimEnd('\') -eq $resolvedParent.TrimEnd('\')) { throw 'Root operation refused.' }
}
function Save-Manifest($Manifest, [string]$Path) {
    $Manifest | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $Path -Encoding UTF8
}
function Get-TreeHashes([string]$Path) {
    $result = [ordered]@{}
    foreach ($file in Get-ChildItem -LiteralPath $Path -File -Recurse) {
        $relative = $file.FullName.Substring($Path.TrimEnd('\').Length + 1)
        $result[$relative] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    }
    return $result
}
if ($Mode -eq 'Restore') {
    if (-not $SessionPath) { throw 'Restore requires -SessionPath from the installation report.' }
    Assert-ChildPath $SessionPath $setupPath
    $manifestPath = Join-Path $SessionPath 'installation.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if ($manifest.gamePath -ne $GamePath -or $manifest.savePath -ne $SavePath) { throw 'Installation path mismatch.' }
    if ($manifest.status -eq 'restored') { Write-Output 'Original mod environment is already restored.'; exit 0 }
    foreach ($entry in $manifest.suspendedMods) {
        Assert-ChildPath $entry.original $enabledPath
        Assert-ChildPath $entry.suspended $disabledPath
        if ((Test-Path -LiteralPath $entry.original) -and (Test-Path -LiteralPath $entry.suspended)) {
            throw "Both copies exist; will not overwrite: $($entry.original)"
        }
        if (-not (Test-Path -LiteralPath $entry.original) -and -not (Test-Path -LiteralPath $entry.suspended)) {
            throw "Cannot locate original mod: $($entry.original)"
        }
    }
    $installedMod = Join-Path $enabledPath $modName
    $retainedMod = Join-Path $disabledPath $modName
    Assert-ChildPath $installedMod $enabledPath
    Assert-ChildPath $retainedMod $disabledPath
    if (Test-Path -LiteralPath $installedMod) {
        if (Test-Path -LiteralPath $retainedMod) { throw "Refusing to overwrite $retainedMod" }
        Move-Item -LiteralPath $installedMod -Destination $retainedMod
    }
    foreach ($entry in $manifest.suspendedMods) {
        if (Test-Path -LiteralPath $entry.suspended) {
            Move-Item -LiteralPath $entry.suspended -Destination $entry.original
        }
    }
    Copy-Item -LiteralPath (Join-Path $SessionPath 'backup\UMM-Params.xml') -Destination $paramsPath -Force
    $manifest.status = 'restored'
    $manifest | Add-Member -NotePropertyName restoredUtc -NotePropertyValue ([DateTime]::UtcNow.ToString('o')) -Force
    Save-Manifest $manifest $manifestPath
    Write-Output 'Original enabled mods and UMM settings restored. Test saves and backups retained.'
    exit 0
}

$archivePath = Join-Path $projectPath ('outputs\CarrierOperations-' + $Version + '-integration-preview.zip')
$testSaveSource = Join-Path $setupPath 'CO_TEST_CARRIER_2045-07-08.gz'
$testSaveDestination = Join-Path $SavePath 'CO_TEST_CARRIER_2045-07-08.gz'
foreach ($required in @($archivePath,$testSaveSource,$paramsPath)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) { throw "Missing prerequisite: $required" }
}
if (-not (Select-String -LiteralPath (Join-Path $SavePath 'PlayerOptions.TIProfile') -Pattern '^UseMods:True$' -Quiet)) {
    throw 'The game profile must have UseMods enabled before this setup can proceed.'
}
if ((Test-Path -LiteralPath (Join-Path $enabledPath $modName)) -or
    (Test-Path -LiteralPath (Join-Path $disabledPath $modName)) -or (Test-Path -LiteralPath $testSaveDestination)) {
    throw 'Test mod or save already exists. Refusing to replace it.'
}
if (-not $SessionPath) { $SessionPath = Join-Path $setupPath ('session-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
Assert-ChildPath $SessionPath $setupPath
if (Test-Path -LiteralPath $SessionPath) { throw 'Session directory must be new.' }
New-Item -ItemType Directory -Path $SessionPath | Out-Null
$backupPath = Join-Path $SessionPath 'backup'
$stagePath = Join-Path $SessionPath 'stage'
New-Item -ItemType Directory -Path $backupPath,$stagePath | Out-Null
# Validate each ZIP path before extraction; only our named mod root is accepted.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($archivePath)
try {
    foreach ($entry in $archive.Entries) {
        if (-not $entry.FullName.StartsWith($modName + '/', [StringComparison]::Ordinal)) { throw 'Unexpected archive root.' }
        Assert-ChildPath (Join-Path $stagePath $entry.FullName) $stagePath
    }
} finally { $archive.Dispose() }
[IO.Compression.ZipFile]::ExtractToDirectory($archivePath,$stagePath)
$stagedMod = Join-Path $stagePath $modName
$modInfo = Get-Content -LiteralPath (Join-Path $stagedMod 'ModInfo.json') -Raw | ConvertFrom-Json
if ($modInfo.Id -ne 'CarrierOperations' -or $modInfo.Version -ne $Version) { throw 'Unexpected mod package.' }
foreach ($file in Get-ChildItem -LiteralPath $stagedMod -File -Recurse) {
    if ($file.FullName.ToLowerInvariant().Contains('.json') -and $file.Name -ne 'ModInfo.json') {
        if ($file.DirectoryName -ne $stagedMod -or $file.Name -notmatch '^TI\w+Template\.json$') {
            throw "Non-template JSON would be scanned by the game: $($file.FullName)"
        }
        $text = [IO.File]::ReadAllText($file.FullName).TrimStart()
        if (-not $text.StartsWith('[')) { throw 'A native template file is not an array.' }
    }
}
$tag = 'CO-Test-' + (Split-Path $SessionPath -Leaf).Substring(8)
$suspended = @()
$pendingLine = @(Get-Content -LiteralPath (Join-Path $SavePath 'PlayerOptions.TIProfile') |
    Where-Object { $_.StartsWith('ModsToUninstall:') })
$pendingRemoval = @()
if ($pendingLine.Count -gt 1) { throw 'Duplicate pending-uninstall setting.' }
if ($pendingLine.Count -eq 1) {
    $pending = $pendingLine[0].Substring('ModsToUninstall:'.Length) | ConvertFrom-Json
    $pendingRemoval = @($pending.PSObject.Properties | Select-Object -ExpandProperty Name)
}
foreach ($mod in Get-ChildItem -LiteralPath $enabledPath -Directory) {
    if ($pendingRemoval -contains $mod.Name) { throw "Game has scheduled this mod for uninstall: $($mod.Name)" }
    # Keep the original directory name: Steam's startup sync recognizes subscriptions
    # in Disabled by this name and will otherwise copy them back into Enabled.
    $destination = Join-Path $disabledPath $mod.Name
    Assert-ChildPath $mod.FullName $enabledPath
    Assert-ChildPath $destination $disabledPath
    if (Test-Path -LiteralPath $destination) { throw "Suspension target exists: $destination" }
    $suspended += [ordered]@{name=$mod.Name; original=$mod.FullName; suspended=$destination; hashes=(Get-TreeHashes $mod.FullName)}
}
Copy-Item -LiteralPath $paramsPath -Destination (Join-Path $backupPath 'UMM-Params.xml')
foreach ($name in @('PlayerOptions.TIProfile','humanfirst_vanilla.gz','ExitSave.gz','Autosave.gz','Autosave2.gz','Autosave3.gz','CombatAutosave.gz')) {
    $source = Join-Path $SavePath $name
    if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination (Join-Path $backupPath $name) }
}
$logRoot = Join-Path $env:USERPROFILE 'AppData\LocalLow\Pavonis Interactive\TerraInvicta'
foreach ($name in @('Player.log','Player-prev.log')) {
    $source = Join-Path $logRoot $name
    if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination (Join-Path $backupPath $name) }
}
$manifest = [ordered]@{
    version=1;status='prepared';tag=$tag;createdUtc=[DateTime]::UtcNow.ToString('o')
    gamePath=$GamePath;savePath=$SavePath;packagePath=$archivePath
    packageSHA256=(Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash
    testSave=$testSaveDestination;testSaveSHA256=(Get-FileHash -LiteralPath $testSaveSource -Algorithm SHA256).Hash
    suspendedMods=$suspended;installedFiles=(Get-TreeHashes $stagedMod)
    gameLaunched=$false;runtimeValidated=$false
}
$manifestPath = Join-Path $SessionPath 'installation.json'
Save-Manifest $manifest $manifestPath
foreach ($entry in $suspended) { Move-Item -LiteralPath $entry.original -Destination $entry.suspended }
$manifest.status='original-mods-suspended'; Save-Manifest $manifest $manifestPath
Copy-Item -LiteralPath $stagedMod -Destination (Join-Path $enabledPath $modName) -Recurse
[xml]$params = Get-Content -LiteralPath $paramsPath -Raw
$carrier = $params.Param.ModParams.SelectSingleNode("Mod[@Id='CarrierOperations']")
if ($null -eq $carrier) {
    $carrier = $params.CreateElement('Mod')
    $carrier.SetAttribute('Id','CarrierOperations')
    [void]$params.Param.ModParams.AppendChild($carrier)
}
$carrier.SetAttribute('Enabled','true')
$params.Save($paramsPath)
Copy-Item -LiteralPath $testSaveSource -Destination $testSaveDestination
$installedHashes = Get-TreeHashes (Join-Path $enabledPath $modName)
foreach ($key in $manifest.installedFiles.Keys) {
    if ($installedHashes[$key] -ne $manifest.installedFiles[$key]) { throw "Installed file mismatch: $key" }
}
if ((Get-FileHash -LiteralPath $testSaveDestination -Algorithm SHA256).Hash -ne $manifest.testSaveSHA256) { throw 'Test save copy mismatch.' }
foreach ($entry in $suspended) {
    $actual = Get-TreeHashes $entry.suspended
    foreach ($key in $entry.hashes.Keys) {
        if ($actual[$key] -ne $entry.hashes[$key]) { throw "Suspended mod changed: $($entry.name)\$key" }
    }
}
$manifest.status='installed'; Save-Manifest $manifest $manifestPath
Write-Output "Installed carrier test environment. Session: $SessionPath"
Write-Output "Load save: $testSaveDestination"
Write-Output 'No Steam subscriptions changed. Launch and gameplay checks remain pending.'

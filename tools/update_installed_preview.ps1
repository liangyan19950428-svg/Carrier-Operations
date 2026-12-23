param(
    [string]$Version = '0.10.0',
    [string]$GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta',
    [string]$SavePath = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'My Games\TerraInvicta\Saves'),
    [string]$SessionName = 'carrier-airports-cleanup-20261028-0100'
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$workRoot = Join-Path $projectRoot 'work\test-setup'
$sessionRoot = Join-Path $workRoot $SessionName
$enabledRoot = Join-Path $GamePath 'Mods\Enabled'
$modRoot = Join-Path $enabledRoot 'Carrier Operations Integration Preview'
$packagePath = Join-Path $projectRoot ('outputs\CarrierOperations-' + $Version + '-integration-preview.zip')
$stageRoot = Join-Path $sessionRoot 'stage'
$backupRoot = Join-Path $sessionRoot 'previous-installation'
$cacheRoot = Join-Path $sessionRoot 'retired-cache'

function Assert-Child([string]$Path, [string]$Parent) {
    $full = [IO.Path]::GetFullPath($Path)
    $root = [IO.Path]::GetFullPath($Parent).TrimEnd('\') + '\'
    if (-not $full.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path outside intended directory: $full"
    }
}
function Assert-Hash([string]$Path, [string]$Hash) {
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Hash) { throw "Hash mismatch: $Path" }
}
Assert-Child $sessionRoot $workRoot
Assert-Child $modRoot $enabledRoot
if (Get-Process -Name TerraInvicta -ErrorAction SilentlyContinue) { throw 'Exit Terra Invicta before updating.' }
if (Test-Path -LiteralPath $sessionRoot) { throw 'Update session already exists; inspect its record before retrying.' }
$oldInfo = Get-Content -LiteralPath (Join-Path $modRoot 'ModInfo.json') -Raw | ConvertFrom-Json
if ($oldInfo.Id -ne 'CarrierOperations') { throw 'Installed mod identity differs.' }
if ($oldInfo.Version -eq $Version) { throw 'Requested version is already installed.' }

# Inspect archive traversal and identity before copying any game files.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($packagePath)
try {
    foreach ($entry in $archive.Entries) {
        if (-not $entry.FullName.StartsWith('Carrier Operations Integration Preview/', [StringComparison]::Ordinal)) {
            throw 'Unexpected archive root.'
        }
        Assert-Child (Join-Path $stageRoot $entry.FullName) $stageRoot
    }
} finally { $archive.Dispose() }
[IO.Directory]::CreateDirectory($sessionRoot) | Out-Null
[IO.Compression.ZipFile]::ExtractToDirectory($packagePath, $stageRoot)
$stageMod = Join-Path $stageRoot 'Carrier Operations Integration Preview'
$newInfo = Get-Content -LiteralPath (Join-Path $stageMod 'ModInfo.json') -Raw | ConvertFrom-Json
if ($newInfo.Id -ne 'CarrierOperations' -or $newInfo.Version -ne $Version) { throw 'Package identity differs.' }
$manifest = Get-Content -LiteralPath (Join-Path $stageMod 'preview-manifest.txt') -Raw | ConvertFrom-Json
foreach ($property in $manifest.files.PSObject.Properties) {
    Assert-Child (Join-Path $stageMod $property.Name) $stageMod
    Assert-Hash (Join-Path $stageMod $property.Name) $property.Value
}
$oldFiles = @(Get-ChildItem -LiteralPath $modRoot -Recurse -File)
$newFiles = @(Get-ChildItem -LiteralPath $stageMod -Recurse -File)
$oldHashes = [ordered]@{}
$newHashes = [ordered]@{}
foreach ($file in $newFiles) {
    $relative = $file.FullName.Substring($stageMod.Length + 1)
    $newHashes[$relative] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
}
$caches = @()
foreach ($file in $oldFiles) {
    $relative = $file.FullName.Substring($modRoot.Length + 1)
    $oldHashes[$relative] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    if (-not $newHashes.Contains($relative)) {
        if ($relative -match '^CarrierOperations\.dll\.[0-9]+\.cache(?:\.pdb)?$') { $caches += $file }
        else { throw "Unrecognized old file would be lost: $relative" }
    }
    $destination = Join-Path $backupRoot $relative
    Assert-Child $destination $backupRoot
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
    Copy-Item -LiteralPath $file.FullName -Destination $destination
    Assert-Hash $destination $oldHashes[$relative]
}
$saves = [ordered]@{}
foreach ($name in @('ExitSave.gz','CombatAutosave.gz','Destroysave02060_2045-7-25.gz')) {
    $source = Join-Path $SavePath $name
    if (-not (Test-Path -LiteralPath $source)) { continue }
    $saves[$name] = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
    $destination = Join-Path $sessionRoot ('save-backup\' + $name)
    Assert-Child $destination $sessionRoot
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
    Copy-Item -LiteralPath $source -Destination $destination
    Assert-Hash $destination $saves[$name]
}
$record = [ordered]@{
    status='prepared'; version=$Version; previousVersion=$oldInfo.Version
    installedPath=$modRoot; backupPath=$backupRoot; sourceSaveDirectory=$SavePath
    protectedSaves=$saves; previousFiles=$oldHashes; newFiles=$newHashes
    packageSHA256=(Get-FileHash -LiteralPath $packagePath -Algorithm SHA256).Hash
    gameLaunched=$false; otherModsChanged=$false; originalSavesChanged=$false
}
$recordPath = Join-Path $sessionRoot 'update-installation.json'
$record | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $recordPath -Encoding UTF8
if (Get-Process -Name TerraInvicta -ErrorAction SilentlyContinue) { throw 'Game started during preflight.' }
try {
    [IO.Directory]::CreateDirectory($cacheRoot) | Out-Null
    foreach ($file in $caches) {
        Assert-Child $file.FullName $modRoot
        $destination = Join-Path $cacheRoot $file.Name
        Assert-Child $destination $cacheRoot
        Move-Item -LiteralPath $file.FullName -Destination $destination
    }
    foreach ($file in $newFiles) {
        $relative = $file.FullName.Substring($stageMod.Length + 1)
        $destination = Join-Path $modRoot $relative
        Assert-Child $destination $modRoot
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $destination -Force
    }
    foreach ($relative in $newHashes.Keys) { Assert-Hash (Join-Path $modRoot $relative) $newHashes[$relative] }
    if (@(Get-ChildItem -LiteralPath $modRoot -Recurse -File).Count -ne $newHashes.Count) { throw 'Installed file count differs.' }
    foreach ($name in $saves.Keys) { Assert-Hash (Join-Path $SavePath $name) $saves[$name] }
    $record.status='installed'
    $record['installedUtc']=[DateTime]::UtcNow.ToString('o')
} catch {
    # Restore original files. New-only files, if any, are retained in the session
    # rather than deleted; every move is explicitly confined to these two roots.
    foreach ($relative in $newHashes.Keys) {
        if ($oldHashes.Contains($relative)) { continue }
        $source = Join-Path $modRoot $relative
        $destination = Join-Path $sessionRoot ('failed-update-files\' + $relative)
        Assert-Child $source $modRoot
        Assert-Child $destination $sessionRoot
        if (Test-Path -LiteralPath $source) {
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
            Move-Item -LiteralPath $source -Destination $destination
        }
    }
    foreach ($relative in $oldHashes.Keys) {
        $destination = Join-Path $modRoot $relative
        Assert-Child $destination $modRoot
        Copy-Item -LiteralPath (Join-Path $backupRoot $relative) -Destination $destination -Force
        Assert-Hash $destination $oldHashes[$relative]
    }
    $record.status='rolled-back'
    $record | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $recordPath -Encoding UTF8
    throw
}
$record | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $recordPath -Encoding UTF8
[pscustomobject]@{status=$record.status;version=$Version;installedPath=$modRoot;verifiedFiles=$newHashes.Count;backupPath=$backupRoot;record=$recordPath;originalSavesChanged=$false} | ConvertTo-Json

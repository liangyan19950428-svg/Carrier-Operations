param(
    [string]$GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'build'),
    [switch]$Workshop
)
$ErrorActionPreference = 'Stop'
if ($Workshop -and -not $PSBoundParameters.ContainsKey('OutputDirectory')) {
    $OutputDirectory = Join-Path $PSScriptRoot 'build\workshop'
}
$managedPath = Join-Path $GamePath 'TerraInvicta_Data\Managed'
$compilerPath = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$references = @(
    'Assembly-CSharp.dll',
    'UnityModManager\UnityModManager.dll',
    'UnityModManager\0Harmony.dll',
    'UnityEngine.CoreModule.dll',
    'UnityEngine.PhysicsModule.dll',
    'UnityEngine.AssetBundleModule.dll',
    'UnityEngine.IMGUIModule.dll',
    'UnityEngine.ImageConversionModule.dll',
    'UnityEngine.UI.dll',
    'UnityEngine.UIModule.dll',
    'Unity.TextMeshPro.dll',
    'Newtonsoft.Json.dll',
    'netstandard.dll'
) | ForEach-Object { Join-Path $managedPath $_ }
foreach ($requiredPath in @($compilerPath) + $references) {
    if (-not (Test-Path -LiteralPath $requiredPath -PathType Leaf)) {
        throw "Missing build dependency: $requiredPath"
    }
}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$sourceFiles = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Recurse -Filter '*.cs' -File |
    Sort-Object FullName | Select-Object -ExpandProperty FullName)
if ($Workshop) {
    # Public packages never contain hooks that seed or accelerate a tagged test save.
    $testingRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'src\Runtime\Testing')).TrimEnd('\') + '\'
    $sourceFiles = @($sourceFiles | Where-Object {
        -not $_.StartsWith($testingRoot, [StringComparison]::OrdinalIgnoreCase)
    })
}
$outputAssembly = Join-Path $OutputDirectory 'CarrierOperations.dll'
$arguments = @('/nologo', '/target:library', '/optimize+', '/warnaserror+', '/langversion:5', "/out:$outputAssembly")
$arguments += $references | ForEach-Object { "/reference:$_" }
$arguments += $sourceFiles
& $compilerPath @arguments
if ($LASTEXITCODE -ne 0) { throw "C# compilation failed ($LASTEXITCODE)." }
$sourceDigests = [ordered]@{}
foreach ($sourcePath in $sourceFiles) {
    $relativePath = $sourcePath.Substring($PSScriptRoot.Length + 1).Replace('\', '/')
    $sourceDigests[$relativePath] = (Get-FileHash -LiteralPath $sourcePath -Algorithm SHA256).Hash
}
$manifest = [ordered]@{
    version = $(if ($Workshop) { '0.12.3' } else { '0.12.3-dev' })
    builtUtc = [DateTime]::UtcNow.ToString('o')
    gameAssemblySHA256 = (Get-FileHash -LiteralPath (Join-Path $managedPath 'Assembly-CSharp.dll') -Algorithm SHA256).Hash
    assemblySHA256 = (Get-FileHash -LiteralPath $outputAssembly -Algorithm SHA256).Hash
    sourceFiles = $sourceFiles.Count
    buildProfile = $(if ($Workshop) { 'workshop-public-beta' } else { 'development-preview' })
    sources = $sourceDigests
    status = $(if ($Workshop) { 'public-beta-gameplay-validation-incomplete' } else { 'development-campaign-integration-not-gameplay-release' })
}
$manifest | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputDirectory 'build-manifest.json') -Encoding UTF8
$manifest | ConvertTo-Json

$ErrorActionPreference = 'Stop'
$project = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$managed = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta\TerraInvicta_Data\Managed'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$refs = @(
    'Assembly-CSharp.dll', 'UnityModManager\UnityModManager.dll', 'UnityModManager\0Harmony.dll',
    'UnityEngine.CoreModule.dll', 'UnityEngine.PhysicsModule.dll', 'UnityEngine.AssetBundleModule.dll',
    'UnityEngine.IMGUIModule.dll', 'UnityEngine.ImageConversionModule.dll', 'UnityEngine.UI.dll',
    'UnityEngine.UIModule.dll', 'Unity.TextMeshPro.dll', 'Newtonsoft.Json.dll', 'netstandard.dll'
) | ForEach-Object { '/reference:' + (Join-Path $managed $_) }
$sources = Get-ChildItem -LiteralPath (Join-Path $project 'src') -Recurse -Filter '*.cs' |
    Select-Object -ExpandProperty FullName
& $compiler /nologo /target:library /langversion:5 /warnaserror+ ('/out:' + (Join-Path $PSScriptRoot 'RuntimeCompile.dll')) $refs $sources
if ($LASTEXITCODE -ne 0) { throw "Runtime compilation failed: $LASTEXITCODE" }
# A library intentionally: do not execute new code under the application-control restriction.
$logic = @(
    (Join-Path $project 'src\Runtime\Persistence\InventoryEnvelope.cs'),
    (Join-Path $project 'src\Runtime\Persistence\InventoryPersistenceSession.cs'),
    (Join-Path $project 'src\Runtime\Persistence\AtomicNativeSave.cs'),
    (Join-Path $PSScriptRoot 'PersistenceTests.cs')
)
& $compiler /nologo /target:library /langversion:5 /warnaserror+ ('/out:' + (Join-Path $PSScriptRoot 'PersistenceTests.dll')) ('/reference:' + (Join-Path $managed 'Newtonsoft.Json.dll')) ('/reference:' + (Join-Path $managed 'netstandard.dll')) $logic
if ($LASTEXITCODE -ne 0) { throw "Persistence tests compilation failed: $LASTEXITCODE" }

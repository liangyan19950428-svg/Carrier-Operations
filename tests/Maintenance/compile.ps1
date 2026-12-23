$ErrorActionPreference = 'Stop'
$project = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$managed = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta\TerraInvicta_Data\Managed'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = @(Get-ChildItem -LiteralPath (Join-Path $project 'src') -Recurse -Filter '*.cs' -File |
    Sort-Object FullName | Select-Object -ExpandProperty FullName)
$sources += Join-Path $PSScriptRoot 'MaintenanceTests.cs'
$references = @(
    'Assembly-CSharp.dll', 'UnityModManager\UnityModManager.dll', 'UnityModManager\0Harmony.dll',
    'UnityEngine.CoreModule.dll', 'UnityEngine.PhysicsModule.dll', 'UnityEngine.AssetBundleModule.dll',
    'UnityEngine.IMGUIModule.dll', 'UnityEngine.ImageConversionModule.dll', 'UnityEngine.UI.dll',
    'UnityEngine.UIModule.dll', 'Unity.TextMeshPro.dll', 'Newtonsoft.Json.dll', 'netstandard.dll'
) | ForEach-Object { '/reference:' + (Join-Path $managed $_) }
# Compile a library only. Do not execute new code under application control.
# Include the real CarrierSupply implementation and its native types; no stubbed
# supply rules are substituted for the production ledger code.
& $compiler /nologo /target:library /langversion:5 /warnaserror+ ('/out:' + (Join-Path $PSScriptRoot 'MaintenanceTests.dll')) $references $sources
if ($LASTEXITCODE -ne 0) { throw "Maintenance tests compilation failed: $LASTEXITCODE" }

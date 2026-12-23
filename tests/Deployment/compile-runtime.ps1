$ErrorActionPreference = 'Stop'
$project = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$managed = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta\TerraInvicta_Data\Managed'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$references = @(
    'Assembly-CSharp.dll','UnityModManager\UnityModManager.dll','UnityModManager\0Harmony.dll',
    'UnityEngine.CoreModule.dll','UnityEngine.PhysicsModule.dll','UnityEngine.AssetBundleModule.dll',
    'UnityEngine.IMGUIModule.dll','UnityEngine.ImageConversionModule.dll','UnityEngine.UI.dll',
    'UnityEngine.UIModule.dll','Unity.TextMeshPro.dll','Newtonsoft.Json.dll','netstandard.dll'
) | ForEach-Object { '/reference:' + (Join-Path $managed $_) }
$sources = Get-ChildItem -LiteralPath (Join-Path $project 'src') -Recurse -Filter '*.cs' |
    Select-Object -ExpandProperty FullName
& $compiler /nologo /target:library /langversion:5 /warnaserror+ ('/out:' + (Join-Path $PSScriptRoot 'RuntimeCompile.dll')) $references $sources
if ($LASTEXITCODE -ne 0) { throw "Runtime compilation failed: $LASTEXITCODE" }
Write-Output ("Compiled " + $sources.Count + " runtime/core sources; no code executed.")

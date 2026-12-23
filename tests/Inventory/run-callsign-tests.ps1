$ErrorActionPreference = 'Stop'
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$managed = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta\TerraInvicta_Data\Managed'
$nativeNames = Join-Path (Split-Path $managed -Parent) 'StreamingAssets\Namelists\SpaceAssetName.csv'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$output = Join-Path $project 'work\update-0110\callsign-tests'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$sources = @(Get-ChildItem -LiteralPath (Join-Path $project 'src\Core') -Filter '*.cs' | Select-Object -ExpandProperty FullName)
$sources += Join-Path $project 'src\Runtime\Inventory\InventoryData.cs'
$sources += Join-Path $project 'src\Runtime\Inventory\InventoryCallsigns.cs'
$sources += Join-Path $project 'src\Runtime\Cleanup\AirportCleanupState.cs'
$sources += Join-Path $PSScriptRoot 'CallsignTests.cs'
& $compiler /nologo /target:exe /langversion:5 /warnaserror+ ('/out:' + (Join-Path $output 'CallsignTests.exe')) `
    ('/reference:' + (Join-Path $managed 'Newtonsoft.Json.dll')) ('/reference:' + (Join-Path $managed 'netstandard.dll')) $sources
if ($LASTEXITCODE -ne 0) { throw 'Callsign regression compilation failed.' }
Copy-Item -LiteralPath (Join-Path $managed 'Newtonsoft.Json.dll') -Destination $output -Force
$runtime = '{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"}}}'
[IO.File]::WriteAllText((Join-Path $output 'CallsignTests.runtimeconfig.json'), $runtime)
& 'C:\Program Files\dotnet\dotnet.exe' (Join-Path $output 'CallsignTests.exe') $nativeNames
if ($LASTEXITCODE -ne 0) { throw 'Callsign regression tests failed.' }

$ErrorActionPreference = 'Stop'
$project = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
& (Join-Path $project 'tests\Persistence\compile.ps1')
$managed = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta\TerraInvicta_Data\Managed'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$references = @(
    (Join-Path $project 'tests\Persistence\RuntimeCompile.dll'),
    (Join-Path $managed 'Newtonsoft.Json.dll'),
    (Join-Path $managed 'netstandard.dll')
) | ForEach-Object { '/reference:' + $_ }
& $compiler /nologo /target:library /langversion:5 /warnaserror+ ('/out:' + (Join-Path $PSScriptRoot 'InventoryTests.dll')) $references (Join-Path $PSScriptRoot 'InventoryTests.cs')
if ($LASTEXITCODE -ne 0) { throw "Inventory tests compilation failed: $LASTEXITCODE" }

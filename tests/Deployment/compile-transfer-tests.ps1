$ErrorActionPreference = 'Stop'
$project = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$managed = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta\TerraInvicta_Data\Managed'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = @(Get-ChildItem -LiteralPath (Join-Path $project 'src\Core') -Filter '*.cs' |
    Select-Object -ExpandProperty FullName)
$sources += Join-Path $project 'src\Runtime\Inventory\InventoryData.cs'
$sources += Join-Path $project 'src\Runtime\Inventory\HangarTransfer.cs'
$sources += Join-Path $PSScriptRoot 'TransferTests.cs'
& $compiler /nologo /target:exe /langversion:5 /warnaserror+ `
    ('/reference:' + (Join-Path $managed 'Newtonsoft.Json.dll')) `
    ('/reference:' + (Join-Path $managed 'netstandard.dll')) `
    ('/out:' + (Join-Path $PSScriptRoot 'TransferTests.exe')) $sources
if ($LASTEXITCODE -ne 0) { throw "Transfer tests compilation failed: $LASTEXITCODE" }
Write-Output 'Transfer regression tests compiled only. Not executed; no application-control workaround attempted.'

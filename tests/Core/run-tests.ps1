$ErrorActionPreference = 'Stop'
$projectRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sourceFiles = Get-ChildItem -LiteralPath (Join-Path $projectRoot 'src\Core') -Filter '*.cs' |
    Select-Object -ExpandProperty FullName
$outputPath = Join-Path $PSScriptRoot 'CoreTests.exe'
& $compiler /nologo /target:exe /langversion:5 /warnaserror+ "/out:$outputPath" $sourceFiles (Join-Path $PSScriptRoot 'CoreTests.cs')
if ($LASTEXITCODE -ne 0) { throw "Core test compilation failed: $LASTEXITCODE" }
& $outputPath
if ($LASTEXITCODE -ne 0) { throw "Core tests failed: $LASTEXITCODE" }

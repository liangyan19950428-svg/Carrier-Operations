$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$outputFolder = Join-Path $projectRoot 'work\update-0110\localization-tests'
New-Item -ItemType Directory -Path $outputFolder -Force | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$outputExe = Join-Path $outputFolder 'LocalizationHarness.exe'
& $compiler /nologo /target:exe /langversion:5 /warnaserror+ "/out:$outputExe" (Join-Path $PSScriptRoot 'LocalizationHarness.cs') (Join-Path $projectRoot 'src\Runtime\UI\AviationText.cs') (Join-Path $projectRoot 'src\Runtime\UI\AviationEnglish.cs')
if ($LASTEXITCODE -ne 0) { throw 'Localization harness compilation failed.' }
& $outputExe
if ($LASTEXITCODE -ne 0) { throw 'Localization harness failed.' }

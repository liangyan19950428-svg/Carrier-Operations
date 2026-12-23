$ErrorActionPreference = 'Stop'
$projectRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$compilerPath = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$outputFile = Join-Path $PSScriptRoot 'HangarLayoutTests.exe'
& $compilerPath /nologo /target:exe /langversion:5 /warnaserror+ "/out:$outputFile" `
    (Join-Path $projectRoot 'src\Runtime\Hangars\HangarPairLayout.cs') `
    (Join-Path $PSScriptRoot 'HangarLayoutTests.cs')
if ($LASTEXITCODE -ne 0) { throw "Hangar test compilation failed ($LASTEXITCODE)." }
Write-Output 'Compiled only. Tests have not been executed.'

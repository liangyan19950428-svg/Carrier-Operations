param([string]$ModDll = (Join-Path $PSScriptRoot '..\..\build\CarrierOperations.dll'))
$ErrorActionPreference = 'Stop'
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$output = Join-Path $project 'work\airport-service-010\tests'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$json = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta\TerraInvicta_Data\Managed\Newtonsoft.Json.dll'
$standard = Join-Path ([IO.Path]::GetDirectoryName($json)) 'netstandard.dll'
Copy-Item -LiteralPath $json -Destination $output -Force
# The public inventory schema now references both aircraft and carrier refit
# orders. Use the built schema and compile only the internal clock with its tests.
$assembly = (Resolve-Path -LiteralPath $ModDll).Path
Copy-Item -LiteralPath $assembly -Destination $output -Force
$sources = @('src\Runtime\Stations\AirportRecoveryLedger.cs', 'tests\Stations\AirportRecoveryTests.cs') | ForEach-Object { Join-Path $project $_ }
$executable = Join-Path $output 'AirportRecoveryTests.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror+ /langversion:5 /target:exe "/out:$executable" "/reference:$json" "/reference:$standard" "/reference:$assembly" @sources
if ($LASTEXITCODE -ne 0) { throw 'Airport recovery test compilation failed.' }
$runtime = '{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"}}}'
[IO.File]::WriteAllText((Join-Path $output 'AirportRecoveryTests.runtimeconfig.json'), $runtime)
& 'C:\Program Files\dotnet\dotnet.exe' $executable
if ($LASTEXITCODE -ne 0) { throw 'Airport recovery tests failed.' }

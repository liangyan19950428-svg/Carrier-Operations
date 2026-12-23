#requires -Version 7.0
param(
    [ValidateSet('inspect','publish')][string]$Mode = 'inspect',
    [Parameter(Mandatory)][string]$Snapshot,
    [string]$Stage,
    [string]$GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$bin = Join-Path $root 'work\workshop-client'
[void][IO.Directory]::CreateDirectory($bin)
$data = Join-Path $GamePath 'TerraInvicta_Data'
foreach ($part in 'Managed\com.rlabrecque.steamworks.net.dll','Managed\UnityEngine.CoreModule.dll','Plugins\x86_64\steam_api64.dll') {
    Copy-Item -LiteralPath (Join-Path $data $part) -Destination $bin -Force
}
[IO.File]::WriteAllText((Join-Path $bin 'steam_appid.txt'), '1176470',[Text.Encoding]::ASCII)
$exe = Join-Path $bin 'WorkshopUpdate.exe'
$lib = Join-Path $bin 'com.rlabrecque.steamworks.net.dll'
$src = Join-Path $PSScriptRoot 'WorkshopUpdate.cs'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /langversion:5 /optimize+ /warnaserror+ /target:exe /platform:x64 /codepage:65001 "/out:$exe" "/reference:$lib" $src
if ($LASTEXITCODE -ne 0) { throw 'Workshop client compilation failed.' }
$arguments = @($Mode,$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Snapshot))
if ($Mode -eq 'publish') {
    $stageRoot=(Resolve-Path -LiteralPath $Stage).Path
    $check=Get-Content -LiteralPath (Join-Path $stageRoot 'verified.json') -Raw | ConvertFrom-Json -AsHashtable
    if ($check.item -ne '3832204754' -or (Test-Path -LiteralPath (Join-Path $stageRoot 'receipt.txt'))) { throw 'Wrong item or previously attempted upload.' }
    if ($check.baseline -cne (Get-Content -LiteralPath (Join-Path $Snapshot 'stamp.txt') -Raw).Trim() -or $check.priorDescription -cne (Get-FileHash -LiteralPath (Join-Path $Snapshot 'description.txt')).Hash) { throw 'Remote snapshot changed since staging.' }
    $entries = @(Get-ChildItem -LiteralPath $stageRoot -Recurse -Force)
    if ($entries.Where({ $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) {throw 'Unexpected link in release.'}
    $actual = @($entries | Where-Object { -not $_.PSIsContainer })
    if ($actual.Count -ne (1 + $check.files.Count)) { throw 'Stage changed after verification.' }
    foreach ($entry in $actual) {
        $name=[IO.Path]::GetRelativePath($stageRoot,$entry.FullName).Replace('\','/')
        if ($name -ceq 'verified.json') {continue}
        if ($check.files[$name] -cne (Get-FileHash -LiteralPath $entry.FullName).Hash) { throw "Unexpected or changed file $name" }
    }
    $arguments += $stageRoot
}
Push-Location -LiteralPath $bin
try {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "Workshop client failed ($LASTEXITCODE)." }
} finally { Pop-Location }



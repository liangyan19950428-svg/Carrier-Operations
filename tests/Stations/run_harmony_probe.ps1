# Load game assemblies in a disposable process. No campaign or save is loaded.
param(
    [string]$GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta',
    [string]$ModDll = (Join-Path $PSScriptRoot '..\..\build\workshop\CarrierOperations.dll'),
    [string]$OldModDll
)
$ErrorActionPreference = 'Stop'
$managed = (Resolve-Path -LiteralPath (Join-Path $GamePath 'TerraInvicta_Data\Managed')).Path
$folder = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\work\harmony-probe'))
[void][IO.Directory]::CreateDirectory($folder)
$probe = Join-Path $folder 'HarmonyProbe.exe'
$refs = @('Assembly-CSharp.dll','UnityModManager\0Harmony.dll','netstandard.dll','UnityEngine.CoreModule.dll','UnityEngine.UI.dll') |
    ForEach-Object { '/reference:' + (Join-Path $managed $_) }
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /optimize+ /warnaserror+ /langversion:5 "/out:$probe" @refs (Join-Path $PSScriptRoot 'HarmonyProbe.cs')
if ($LASTEXITCODE -ne 0) { throw 'Harmony probe compilation failed.' }
if ($OldModDll) {
    & $probe $managed (Resolve-Path -LiteralPath $OldModDll).Path old
    if ($LASTEXITCODE -ne 0) { throw 'The old build did not reproduce the expected failure.' }
}
& $probe $managed (Resolve-Path -LiteralPath $ModDll).Path new
if ($LASTEXITCODE -ne 0) { throw 'Harmony probe failed.' }

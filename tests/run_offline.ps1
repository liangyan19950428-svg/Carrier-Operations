#requires -Version 7.0
# Reproducible checks for a clean checkout. Does not require Steam, Unity or a save.
$ErrorActionPreference = 'Stop'
foreach ($check in 'UI/audit_localization.py','Logistics/audit_transfers.py','Logistics/audit_blueprint_selection.py') {
    & python -X utf8 -B (Join-Path $PSScriptRoot $check)
    if ($LASTEXITCODE -ne 0) { throw "Failed check $check" }
}
& (Join-Path $PSScriptRoot 'Core/run-tests.ps1')
& (Join-Path $PSScriptRoot 'UI/run-localization-tests.ps1')
& (Join-Path $PSScriptRoot 'Stations/test_ground_economy.ps1')

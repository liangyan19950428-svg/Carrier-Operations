$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
Add-Type -Path (Join-Path $projectRoot 'src\Core\GroundAirportRules.cs')
$script:checks = 0
function Assert-Near($actual, $expected, $label) {
    $script:checks++
    if ([Math]::Abs($actual - $expected) -gt 0.000001) { throw "$label expected $expected, actual $actual" }
}
foreach ($tier in 1..3) {
    Assert-Near ([CarrierOperations.Core.GroundAirportRules]::PowerMW($tier, 0.01)) (@(20,60,160)[$tier-1]) 'asteroid'
    Assert-Near ([CarrierOperations.Core.GroundAirportRules]::PowerMW($tier, 0.05)) (@(20,60,160)[$tier-1]) 'lower boundary'
    Assert-Near ([CarrierOperations.Core.GroundAirportRules]::PowerMW($tier, 0.165)) (@(30,90,240)[$tier-1]) 'Moon'
    Assert-Near ([CarrierOperations.Core.GroundAirportRules]::PowerMW($tier, 0.2)) (@(30,90,240)[$tier-1]) 'middle boundary'
    Assert-Near ([CarrierOperations.Core.GroundAirportRules]::PowerMW($tier, 0.38)) (@(60,180,480)[$tier-1]) 'Mars'
    Assert-Near ([CarrierOperations.Core.GroundAirportRules]::PowerMW($tier, 0.5)) (@(60,180,480)[$tier-1]) 'upper boundary'
    Assert-Near ([CarrierOperations.Core.GroundAirportRules]::PowerMW($tier, 1.0)) (@(100,300,800)[$tier-1]) 'Earth gravity'
    Assert-Near ([CarrierOperations.Core.GroundAirportRules]::MiningMultiplier($tier)) (@(1.01,1.02,1.05)[$tier-1]) 'local production'
    Assert-Near ([CarrierOperations.Core.GroundAirportRules]::LaunchDeltaV(10, $tier)) (10-$tier) 'launch budget'
}
Assert-Near ([CarrierOperations.Core.GroundAirportRules]::LaunchDeltaV(10, 0)) 10 'no active airport'
Assert-Near ([CarrierOperations.Core.GroundAirportRules]::LaunchDeltaV(-1, 3)) -1 'unreachable ascent preserved'
Assert-Near ([CarrierOperations.Core.GroundAirportRules]::PowerMW(0, 1)) 0 'invalid tier'
if (-not [double]::IsPositiveInfinity([CarrierOperations.Core.GroundAirportRules]::LaunchDeltaV([double]::PositiveInfinity, 3))) { throw 'Unreachable infinity changed' }
if (-not [double]::IsNaN([CarrierOperations.Core.GroundAirportRules]::LaunchDeltaV([double]::NaN, 3))) { throw 'Invalid native cost changed' }
$script:checks += 2
Write-Output "$script:checks ground airport economy cases passed. Unity runtime not exercised."

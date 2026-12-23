#requires -Version 7.0
# Read-only against Steam. A mismatch is never a reason to submit again automatically.
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [ValidatePattern('^\d+$')][string]$ReplyId,
    [string]$ExpectedReply,
    [string]$GamePath = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$work = Join-Path $root ('work\workshop-' + $Version.Replace('.',''))
$stage = Join-Path $work 'staged'
$id = '3832204754'
function Read-WorkshopText([string]$Path) {
    return [IO.File]::ReadAllText($Path).Replace(([Environment]::NewLine),[string][char]10).Trim()
}
function ConvertFrom-WorkshopHtml([string]$Html) {
    $plain = ($Html -replace '(?i)<br\s*/?>',[string][char]10) -replace '<[^>]+>',''
    return [Net.WebUtility]::HtmlDecode($plain).Replace([string][char]13,'').Trim()
}
if ($ExpectedReply -and !$ReplyId) { throw 'A reply ID is required when comparing text.' }
$check = Read-WorkshopText (Join-Path $stage 'verified.json') | ConvertFrom-Json
$receipt = Read-WorkshopText (Join-Path $stage 'receipt.txt')
if ($check.version -cne $Version -or $check.item -ne $id -or !$receipt.Contains("Steam result=k_EResultOK, item=$id, needsAgreement=False")) {
    throw 'No matching success receipt. Inspect the Workshop item before deciding how to proceed.'
}
$snapshot = Join-Path $work ('live-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff'))
$result = & (Join-Path $PSScriptRoot 'workshop_client.ps1') -Mode inspect -Snapshot $snapshot -GamePath $GamePath
$stamp = (Read-WorkshopText (Join-Path $snapshot 'stamp.txt')).Split('/')[0]
if (($result -join ' ') -notmatch 'size=(\d+),.*cached=False' -or [long]$Matches[1] -ne $check.contentBytes -or [long]$stamp -le [long]($check.baseline.Split('/')[0])) {
    throw "Unexpected size, timestamp or cached Steam query. $result"
}
if ((Read-WorkshopText (Join-Path $snapshot 'description.txt')) -cne (Read-WorkshopText (Join-Path $stage 'new-description.txt'))) {
    throw 'The live description differs from staging.'
}
$main = "https://steamcommunity.com/sharedfiles/filedetails/?id=$id"
$notes = "https://steamcommunity.com/sharedfiles/filedetails/changelog/$id"
$nonce = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
$page = (Invoke-WebRequest -Uri "$main&l=english&v=$nonce" -UseBasicParsing -TimeoutSec 25).Content
$changes = (Invoke-WebRequest -Uri ("{0}?l=english&v={1}" -f $notes,$nonce) -UseBasicParsing -TimeoutSec 25).Content
$summary = [regex]::Match($page,'(?s)id="highlightContent"[^>]*>(.{1,320})').Groups[1].Value
if (!$summary.Contains("<b>$Version ") -or !$page.Contains('class="workshopItemTitle">Carrier Operations - 航母与舰载机</div>')) { throw 'Public item or version mismatch.' }
$body = [regex]::Match($changes,('(?s)<p id="' + $stamp + '">(.*?)</p>')).Groups[1].Value
if ((ConvertFrom-WorkshopHtml $body) -cne (Read-WorkshopText (Join-Path $stage 'changes.txt'))) { throw 'The public change notes have not been verified.' }
$report = [ordered]@{
    verifiedUtc=[DateTime]::UtcNow.ToString('o'); item=$main; version=$Version; bytes=$check.contentBytes
    changelog="$notes#$stamp"; packageSHA256=$check.zip; steamQuery=($result -join ' ')
}
if ($ReplyId) {
    $comment = [regex]::Match($page,('(?s)id="comment_' + $ReplyId + '".*?id="comment_content_' + $ReplyId + '">(.*?)</div>'))
    if (!$comment.Success -or !$comment.Value.Contains('commentthread_workshop_authorbadge')) { throw 'Author reply not found on first page. Check the permalink before any further action.' }
    $text = ConvertFrom-WorkshopHtml $comment.Groups[1].Value
    if (!$text -or ($ExpectedReply -and $ExpectedReply.Trim() -cne $text)) { throw 'Reply text mismatch.' }
    $report.reply="$main#comment_$ReplyId"
    $report.replyText=$text
}
$path = Join-Path $snapshot 'verified-live.json'
$report | ConvertTo-Json | Set-Content -LiteralPath $path -Encoding utf8
Write-Output "Verified $Version - $path"


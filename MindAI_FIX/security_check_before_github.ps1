# Safe GitHub check for MindAI.
# Checks ONLY this folder and ignores template placeholders.
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location -LiteralPath $Root

$badFilePatterns = @(
  'google_oauth.json',
  'mindai_config.json',
  'client_secret*.json',
  '*.mdf',
  '*.ldf',
  '*.bak',
  '*.db',
  '*.sqlite',
  '.env'
)

$badFiles = @()
foreach ($pattern in $badFilePatterns) {
  $badFiles += Get-ChildItem -LiteralPath $Root -Recurse -Force -File -Filter $pattern -ErrorAction SilentlyContinue | Where-Object {
    $_.FullName -notmatch '\\bin\\' -and
    $_.FullName -notmatch '\\obj\\' -and
    $_.FullName -notmatch '\\.git\\'
  }
}

# These are REAL secret patterns. Placeholders like YOUR_PASSWORD and PASTE_CLIENT_SECRET_HERE are allowed.
$filesToScan = Get-ChildItem -LiteralPath $Root -Recurse -Force -File -Include *.cs,*.json,*.config,*.xaml,*.js,*.md,*.txt,*.ps1,*.bat -ErrorAction SilentlyContinue | Where-Object {
  $_.FullName -notmatch '\\bin\\' -and
  $_.FullName -notmatch '\\obj\\' -and
  $_.FullName -notmatch '\\.git\\'
}

$patterns = @(
  'GOCSPX-[A-Za-z0-9_-]+',
  'AIza[0-9A-Za-z_-]{20,}',
  'Server=tcp:.*Password=(?!YOUR_PASSWORD)[^;''"]+'
)

$secretHits = @()
foreach ($f in $filesToScan) {
  $matches = Select-String -LiteralPath $f.FullName -Pattern $patterns -ErrorAction SilentlyContinue
  foreach ($m in $matches) {
    $line = $m.Line
    if ($line -notmatch 'YOUR_' -and $line -notmatch 'PASTE_' -and $line -notmatch 'example') {
      $secretHits += $m
    }
  }
}

if ($badFiles.Count -gt 0 -or $secretHits.Count -gt 0) {
  Write-Host 'STOP: Found files or real secrets that should not be uploaded to GitHub:' -ForegroundColor Red
  $badFiles | ForEach-Object { Write-Host "FILE: $($_.FullName)" -ForegroundColor Red }
  $secretHits | ForEach-Object { Write-Host "TEXT: $($_.Path):$($_.LineNumber) $($_.Line)" -ForegroundColor Red }
  exit 1
}

Write-Host 'OK: clean copy is safe for GitHub. No real secret files found.' -ForegroundColor Green
exit 0

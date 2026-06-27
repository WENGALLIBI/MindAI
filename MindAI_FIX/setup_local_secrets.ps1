# Safe local config setup for MindAI.
# This script creates files in %LOCALAPPDATA%\MindAI, not in the GitHub project.
$ErrorActionPreference = "Stop"
$dir = Join-Path $env:LOCALAPPDATA "MindAI"
New-Item -ItemType Directory -Force -Path $dir | Out-Null

Write-Host "MindAI secure local setup" -ForegroundColor Cyan
Write-Host "Files will be saved here: $dir" -ForegroundColor Yellow
Write-Host "Do NOT upload these files to GitHub." -ForegroundColor Yellow

$clientId = Read-Host "Google OAuth Client ID"
$projectId = Read-Host "Google Project ID"
$clientSecret = Read-Host "Google OAuth Client Secret"

$oauth = @{
  installed = @{
    client_id = $clientId
    project_id = $projectId
    auth_uri = "https://accounts.google.com/o/oauth2/auth"
    token_uri = "https://oauth2.googleapis.com/token"
    auth_provider_x509_cert_url = "https://www.googleapis.com/oauth2/v1/certs"
    client_secret = $clientSecret
    redirect_uris = @("http://localhost")
  }
} | ConvertTo-Json -Depth 5
$oauth | Set-Content -Encoding UTF8 (Join-Path $dir "google_oauth.json")

$conn = Read-Host "Cloud SQL connection string. Leave empty to use local LocalDB"
if (-not [string]::IsNullOrWhiteSpace($conn)) {
  $cfg = @{
    ConnectionStrings = @{
      MindAI = $conn
    }
  } | ConvertTo-Json -Depth 5
  $cfg | Set-Content -Encoding UTF8 (Join-Path $dir "mindai_config.json")
}

Write-Host "Done. Local secrets were created in $dir" -ForegroundColor Green

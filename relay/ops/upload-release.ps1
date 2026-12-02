# Uploads a built SecureApp release (signed Android APK + Windows zip) to the relay so devices can
# self-update (2026-11-21). Run it yourself from a normal PowerShell window - the admin secret is read
# from the Pi's .env into a variable, written to a temp header file for curl, and wiped afterwards. It is
# never printed and never stored in the repo.
#
#   .\relay\ops\upload-release.ps1 -VersionCode 151 -VersionName 0.1.45
#
# Safe to re-run: uploading the same versionCode again just replaces the hosted file. The relay keeps
# serving the old build until each upload finishes, so a failure half-way leaves one platform updated
# and the other on the previous version - re-run to finish.
#
# Order matters only a little: Android first (the phones are what the new chat needs), then Windows.

param(
    [Parameter(Mandatory = $true)][int]$VersionCode,
    [Parameter(Mandatory = $true)][string]$VersionName,
    [string]$ApkPath,
    [string]$WindowsZipPath,
    [string]$RelayUrl = "http://192.168.50.8:8080",
    [string]$PiHost = "secureapp-pi",
    [string]$SshConfig = "C:\Users\dvora\.ssh\config",
    [switch]$SkipAndroid,
    [switch]$SkipWindows
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$projectDir = Join-Path $repoRoot "src\SecureApp.Presentation"

if (-not $ApkPath) {
    $ApkPath = Get-ChildItem -Path (Join-Path $projectDir "bin\Release\net10.0-android") -Recurse -Filter "*-Signed.apk" -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $WindowsZipPath) {
    $WindowsZipPath = Join-Path $projectDir "bin\Release\SecureApp-win-x64-$VersionName.zip"
}

if (-not $SkipAndroid -and (-not $ApkPath -or -not (Test-Path $ApkPath))) { throw "Signed APK not found ($ApkPath). Build it first or pass -ApkPath." }
if (-not $SkipWindows -and -not (Test-Path $WindowsZipPath)) { throw "Windows zip not found ($WindowsZipPath). Build it first or pass -WindowsZipPath." }

Write-Output "Release: $VersionName (versionCode $VersionCode) -> $RelayUrl"
if (-not $SkipAndroid) { Write-Output ("  APK : {0} ({1:N1} MB)" -f $ApkPath, ((Get-Item $ApkPath).Length / 1MB)) }
if (-not $SkipWindows) { Write-Output ("  ZIP : {0} ({1:N1} MB)" -f $WindowsZipPath, ((Get-Item $WindowsZipPath).Length / 1MB)) }

# Read the admin secret straight from the Pi (single-quoted so nothing is expanded locally).
$line = ssh -F $SshConfig $PiHost 'grep -m1 ^SECUREAPP_RELAY_ADMIN_SECRET= ~/SecureApp/relay/SecureApp.Relay/.env'
if (-not $line) { throw "Could not read SECUREAPP_RELAY_ADMIN_SECRET from the Pi." }
$secret = ($line -split '=', 2)[1].Trim().Trim('"').Trim("'")
$headerFile = Join-Path $env:TEMP ("secureapp-upload-{0}.hdr" -f [guid]::NewGuid().ToString("N"))

try {
    # curl reads the header from a file (-H @file) so the secret never shows up on a command line.
    Set-Content -Path $headerFile -Value "X-Admin-Secret: $secret" -Encoding ASCII

    if (-not $SkipAndroid) {
        Write-Output "Uploading Android APK ..."
        $out = curl.exe -sS --fail-with-body -H "@$headerFile" `
            -F "apk=@$ApkPath" -F "versionCode=$VersionCode" -F "versionName=$VersionName" `
            "$RelayUrl/admin/upload/android"
        if ($LASTEXITCODE -ne 0) { throw "Android upload failed: $out" }
        Write-Output "  -> $out"
    }

    if (-not $SkipWindows) {
        Write-Output "Uploading Windows build ..."
        $out = curl.exe -sS --fail-with-body -H "@$headerFile" -H "Content-Type: application/octet-stream" `
            -X POST -T $WindowsZipPath `
            "$RelayUrl/admin/upload/windows?versionCode=$VersionCode&versionName=$VersionName"
        if ($LASTEXITCODE -ne 0) { throw "Windows upload failed: $out" }
        Write-Output "  -> $out"
    }
}
finally {
    if (Test-Path $headerFile) { Remove-Item $headerFile -Force }
    $secret = $null
}

Write-Output ""
Write-Output "Now served by the relay:"
Write-Output ("  android: " + (curl.exe -s "$RelayUrl/download/android/version"))
Write-Output ("  windows: " + (curl.exe -s "$RelayUrl/download/windows/version"))

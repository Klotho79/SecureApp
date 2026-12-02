#!/usr/bin/env bash
# Uploads a release that was already copied to ~/release-upload/ on the Pi into the relay (2026-11-21).
# Runs ON the Pi, so the admin secret is read from the relay's own .env and never leaves the machine.
# Used when the PC cannot reach the relay's admin API directly (e.g. working from Termux over ssh).
#
#   ssh secureapp-pi 'bash ~/release-upload/upload-release-on-pi.sh 151 0.1.45'
set -euo pipefail

CODE="${1:?usage: upload-release-on-pi.sh <versionCode> <versionName>}"
NAME="${2:?usage: upload-release-on-pi.sh <versionCode> <versionName>}"
DIR="$HOME/release-upload"
ENV_FILE="$HOME/SecureApp/relay/SecureApp.Relay/.env"
RELAY="${RELAY_URL:-http://192.168.50.8:8080}"

APK="$(ls -1 "$DIR"/*-Signed.apk | head -n1)"
ZIP="$DIR/SecureApp-win-x64-$NAME.zip"
[ -f "$APK" ] || { echo "APK not found in $DIR"; exit 1; }
[ -f "$ZIP" ] || { echo "Zip not found: $ZIP"; exit 1; }

SECRET="$(grep -m1 '^SECUREAPP_RELAY_ADMIN_SECRET=' "$ENV_FILE" | cut -d= -f2- | tr -d '"' | tr -d "'" | tr -d '\r')"
[ -n "$SECRET" ] || { echo "Admin secret not found in $ENV_FILE"; exit 1; }

# Header goes through a private temp file so the secret never appears in the process list.
HDR="$(mktemp)"; chmod 600 "$HDR"; trap 'rm -f "$HDR"' EXIT
printf 'X-Admin-Secret: %s\n' "$SECRET" > "$HDR"
unset SECRET

echo "Uploading Android APK ($APK) ..."
curl -sS --fail-with-body -H @"$HDR" -F "apk=@$APK" -F "versionCode=$CODE" -F "versionName=$NAME" "$RELAY/admin/upload/android"
echo
echo "Uploading Windows zip ($ZIP) ..."
curl -sS --fail-with-body -H @"$HDR" -H 'Content-Type: application/octet-stream' -X POST -T "$ZIP" "$RELAY/admin/upload/windows?versionCode=$CODE&versionName=$NAME"
echo
echo "Now served by the relay:"
echo -n "  android: "; curl -s "$RELAY/download/android/version"; echo
echo -n "  windows: "; curl -s "$RELAY/download/windows/version"; echo

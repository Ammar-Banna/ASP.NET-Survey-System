#!/usr/bin/env bash
# Encrypted logical backup of the survey database (D-16: RPO 7 days, RTO 2 hours).
#
#   backup.sh export  <connection-string> <out.bacpac.enc>   export + encrypt; the plain .bacpac never stays on disk
#   backup.sh decrypt <in.bacpac.enc> <out.bacpac>           for a restore (see docs/OPERATIONS.md)
#
# BACKUP_PASSPHRASE must be set. Keep it outside GitHub too (a password manager): without it no backup can be read.
set -euo pipefail

: "${BACKUP_PASSPHRASE:?BACKUP_PASSPHRASE is not set}"
# AES-256 with a PBKDF2 key: the artifact of a public repository can be downloaded by anyone signed in to GitHub.
CIPHER=(-aes-256-cbc -pbkdf2 -iter 600000 -md sha256)

case "${1:-}" in
  export)
    conn="$2"; out="$3"
    work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT
    sqlpackage /Action:Export /SourceConnectionString:"$conn" /TargetFile:"$work/db.bacpac" \
      /p:VerifyFullTextDocumentTypesSupported=false /Quiet:true
    openssl enc "${CIPHER[@]}" -salt -in "$work/db.bacpac" -out "$out" -pass env:BACKUP_PASSPHRASE
    echo "bytes=$(stat -c %s "$out") sha256=$(sha256sum "$out" | cut -d' ' -f1)"
    ;;
  decrypt)
    openssl enc -d "${CIPHER[@]}" -in "$2" -out "$3" -pass env:BACKUP_PASSPHRASE
    ;;
  *)
    sed -n '2,7p' "$0"; exit 2
    ;;
esac

#!/usr/bin/env bash
# Download the APCOA FLOW Android app (XAPK = base + splits) from APKPure into tools/recon/work/<version>/ (gitignored)
# and unpack it. Then run extract.sh. See docs/RECON.md, "A new app version".
#   tools/recon/fetch-apk.sh            # list available versions
#   tools/recon/fetch-apk.sh 26.12.1    # download + unpack that version
# Needs: apkeep (brew install apkeep).
set -euo pipefail
APP=com.europark.mobilparkering
HERE="$(cd "$(dirname "$0")" && pwd)"

if [[ $# -eq 0 ]]; then
  apkeep -l -a "$APP" -d apk-pure
  exit 0
fi

VER="$1"
OUT="$HERE/work/$VER"
mkdir -p "$OUT"
apkeep -a "$APP@$VER" -d apk-pure -o acknowledge_dangers=true "$OUT"
rm -rf "$OUT/splits" && mkdir -p "$OUT/splits"
unzip -oq "$OUT/$APP@$VER.xapk" -d "$OUT/splits"
ls -la "$OUT/splits"

#!/usr/bin/env bash
# Pull API knowledge out of the Flutter AOT snapshot (libapp.so) of tools/recon/work/<version>/ (from fetch-apk.sh).
#   tools/recon/extract.sh 26.12.1
# Writes work/<version>/extract/*.txt (gitignored) and refreshes the committed, diffable summary in
# tools/recon/extract/<version>/ (endpoints, hosts, headers, models, fields, dart files). Compare two versions with
#   diff -r tools/recon/extract/26.12.1 tools/recon/extract/<new>
# See docs/RECON.md, "A new app version".
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
VER="$1"
W="$HERE/work/$VER"
OUT="$W/extract"
SUM="$HERE/extract/$VER"
mkdir -p "$OUT" "$SUM"

LIB=$(find "$W/splits" -name 'config.arm*.apk' | sort | tail -1)   # arm64 sorts after armeabi if present
unzip -oq "$LIB" 'lib/*/libapp.so' -d "$OUT/lib"
SO=$(find "$OUT/lib" -name libapp.so | head -1)
echo "libapp.so: $SO"
(cd "$HERE" && shasum -a 256 "${SO#$HERE/}") | tee "$SUM/libapp.sha256"

strings -n 4 "$SO" > "$OUT/strings.txt"

# Dart pool strings sometimes carry a trailing 'r' artefact. Only the unambiguous '/r' is stripped; others
# (e.g. 'claimAvinorr', 'updateLanguager') stay as-is, so check a path ending in 'r' by hand.
grep -oE '^/api/v[0-9]+/[A-Za-z0-9/_-]+' "$OUT/strings.txt" | sed -E 's#/r$#/#' | sort -u > "$SUM/endpoints.txt"
grep -oE 'https?://[A-Za-z0-9._-]+(apcoa|valuespaces|nucleus)[A-Za-z0-9._/-]*' "$OUT/strings.txt" | sort -u > "$SUM/hosts.txt"
grep -E '^[A-Za-z0-9.-]+\.(nucleus\.valuespaces\.io|apcoaflow\.com)$' "$OUT/strings.txt" | sort -u >> "$SUM/hosts.txt"
grep -iE '^(x|cf)[-_][A-Za-z0-9_-]+r?$|^Authorization$' "$OUT/strings.txt" | sort -u > "$SUM/headers.txt"
grep -oE '^[A-Z][A-Za-z0-9]*\([a-zA-Z]+: ' "$OUT/strings.txt" | sed -E 's/: $//' | sort -u > "$SUM/models.txt"
grep -oE '^, [a-zA-Z0-9]+: ?r?$' "$OUT/strings.txt" | sed -E 's/^, //; s/: ?r?$//' | sort -u > "$SUM/fields.txt"
grep -oE 'package:apcoa_flow/[^ ]+\.dart' "$OUT/strings.txt" | grep -vE '\.(g|freezed)\.dart$' | sort -u > "$SUM/dartfiles.txt"
grep -oE '0x4AAAA[A-Za-z0-9_-]+' "$OUT/strings.txt" | sort -u > "$SUM/turnstile-sitekeys.txt"

wc -l "$SUM"/*.txt

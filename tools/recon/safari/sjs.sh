#!/bin/sh
# sjs.sh 'js expression' : run JS in the first Safari tab on app.apcoaflow.com, print the result.
# Needs Safari ▸ Develop ▸ "Allow JavaScript from Apple Events". Used to dump main.dart.js from a logged-in Safari tab
# (Cloudflare blocks curl on app.apcoaflow.com); see docs/RECON.md, "Reading the web app's code".
d=$(cd "$(dirname "$0")" && pwd); f=$(mktemp -t sjs); printf '%s' "$1" > "$f"
osascript "$d/sjs.applescript" "$f"; r=$?; rm -f "$f"; exit $r

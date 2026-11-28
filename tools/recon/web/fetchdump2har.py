#!/usr/bin/env python3
"""Turn a hand-made dump of Safari "Copy as fetch" requests + pasted responses into a HAR, so har.py can index it.

    python3 -I tools/recon/web/fetchdump2har.py "tools/recon/captures/0010 … manual dump" "tools/recon/captures/0010 ….har"

Input, repeated per exchange (marker lines are loose: "request", "response", typos like "repsonse" are fine):
    fetch("https://…", { "body": …, "headers": {…}, "method": "POST", … })
    response
    :status: 200
    Header: value              (response headers, up to the first blank line)
                               (blank line)
    {…}                        (response body, up to the next fetch( / marker line; may be empty)
A fetch with no ":status:" after it gets status 0 (response not captured).
Times: there are none in a manual dump; each entry uses its response `Date` header (else the previous entry's).
Passwords in request bodies (`password`, `oldPassword`, `newPassword`) are replaced by "***": the input file itself
is not changed, so delete or redact it after converting.
"""
import json
import re
import sys
from datetime import datetime, timezone
from email.utils import parsedate_to_datetime

MARKER = re.compile(r"^\s*(request|re[a-z]*on[a-z]*e)\s*$", re.I)  # request / response / repsonse …
PASSWORD = re.compile(r'("(?:old|new)?password"\s*:\s*)"(?:[^"\\]|\\.)*"', re.I)


def split_blocks(lines):
    starts = [i for i, l in enumerate(lines) if l.startswith("fetch(")]
    return [lines[a:b] for a, b in zip(starts, starts[1:] + [len(lines)])]


def parse_block(block):
    end = next(i for i, l in enumerate(block) if l.rstrip() == "})")
    url, opts = json.loads("[" + "\n".join(block[:end + 1])[len("fetch("):-1] + "]")
    rest = [l for l in block[end + 1:]]
    st = next((i for i, l in enumerate(rest) if l.startswith(":status:")), None)
    status, rh, body = 0, [], ""
    if st is not None:
        status = int(rest[st].split(":", 2)[2])
        i = st + 1
        while i < len(rest) and rest[i].strip():
            k, _, v = rest[i].partition(":")
            rh.append({"name": k.strip(), "value": v.strip()})
            i += 1
        tail = [l for l in rest[i:] if not MARKER.match(l)]
        body = "\n".join(tail).strip()
    return url, opts, status, rh, body


def to_entry(url, opts, status, rh, body, prev_t):
    date = next((h["value"] for h in rh if h["name"].lower() == "date"), None)
    t = parsedate_to_datetime(date).astimezone(timezone.utc) if date else prev_t
    req_body = opts.get("body")
    if req_body:
        req_body = PASSWORD.sub(r'\1"***"', req_body)
    qh = [{"name": k, "value": v} for k, v in (opts.get("headers") or {}).items()]
    ct = (opts.get("headers") or {}).get("Content-Type", "")
    res_ct = next((h["value"] for h in rh if h["name"].lower() == "content-type"), "")
    entry = {
        "startedDateTime": t.isoformat().replace("+00:00", "Z"),
        "time": 0,
        "request": {"method": opts.get("method", "GET"), "url": url, "httpVersion": "HTTP/2", "headers": qh,
                    "queryString": [], "cookies": [], "headersSize": -1, "bodySize": len(req_body or "")},
        "response": {"status": status, "statusText": "" if status else "not captured", "httpVersion": "HTTP/2",
                     "headers": rh, "cookies": [], "content": {"size": len(body), "mimeType": res_ct, "text": body},
                     "redirectURL": "", "headersSize": -1, "bodySize": len(body)},
        "cache": {}, "timings": {"send": 0, "wait": 0, "receive": 0},
    }
    if req_body is not None:
        entry["request"]["postData"] = {"mimeType": ct, "text": req_body}
    return entry, t


def main(src, dst):
    lines = open(src, encoding="utf-8").read().splitlines()
    t = datetime.fromtimestamp(0, timezone.utc)
    entries = []
    for block in split_blocks(lines):
        e, t = to_entry(*parse_block(block), t)
        entries.append(e)
    har = {"log": {"version": "1.2", "creator": {"name": "fetchdump2har (manual Safari copy-as-fetch dump)",
                                                  "version": "1.0"}, "entries": entries}}
    json.dump(har, open(dst, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    missing = sum(1 for e in entries if not e["response"]["status"])
    print(f"{len(entries)} entries → {dst}" + (f" ({missing} without a response)" if missing else ""))


if __name__ == "__main__":
    main(*sys.argv[1:3])

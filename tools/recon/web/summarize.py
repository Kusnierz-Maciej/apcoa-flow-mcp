#!/usr/bin/env python3
"""Turn a capture (capture-hook.js JSON array, or a Safari/Chrome HAR) into a redacted Markdown digest.

    python3 -I tools/recon/web/summarize.py "tools/recon/captures/0001 login.har" > digest.md

Raw captures stay in tools/recon/captures/ (gitignored). Only a redacted digest may be quoted in tracked files
(findings go to docs/API-NOTES.md, dated; the sandbox scenario is what we keep). har.py imports this module for
its redaction rules and API host filter. Redaction: bearer/turnstile
tokens, JWTs, passwords, phone numbers and e-mails in bodies and URLs, and long opaque tokens.
"""
import json
import re
import sys
from urllib.parse import urlsplit

API = re.compile(r"nucleus|valuespaces")
JWT = re.compile(r"eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}")
SECRET_KEYS = re.compile(r'("(?:password|oldPassword|accessToken|refreshToken|access_token|refresh_token|id_token|token|pkceToken|faToken|otp|smsCode|verificationCode|authorizationCode|phone|phoneNumber|clientSecret|paymentIntentClientSecret|setupIntentClientSecret|customerEphemeralKeySecret)"\s*:\s*")([^"]*)(")', re.I)
PHONE = re.compile(r"\+\d[\d ]{7,}\d")  # +-prefixed only, so numeric ids survive
EMAIL = re.compile(r"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")
SECRET_HEADERS = re.compile(r"^(authorization|x-turnstile-token|cookie|set-cookie)$", re.I)


def redact(s):
    if s is None:
        return None
    s = JWT.sub("<jwt>", s)
    s = SECRET_KEYS.sub(lambda m: m.group(1) + ("<redacted>" if m.group(2) else "") + m.group(3), s)
    s = EMAIL.sub("<email>", s)
    s = PHONE.sub("<phone>", s)
    return s


def pretty(body):
    if not body:
        return None
    try:
        return json.dumps(json.loads(body), indent=2, ensure_ascii=False)
    except Exception:
        return body


def from_har(har):
    for e in har["log"]["entries"]:
        rq, rs = e["request"], e["response"]
        yield {
            "time": e.get("startedDateTime"),
            "method": rq["method"],
            "url": rq["url"],
            "reqHeaders": {h["name"]: h["value"] for h in rq.get("headers", [])},
            "reqBody": (rq.get("postData") or {}).get("text"),
            "status": rs["status"],
            "resHeaders": {h["name"]: h["value"] for h in rs.get("headers", [])},
            "resBody": (rs.get("content") or {}).get("text"),
            "ms": round(e.get("time") or 0),
        }


def main(path):
    data = json.load(open(path, encoding="utf-8"))
    entries = list(from_har(data)) if isinstance(data, dict) and "log" in data else data
    entries = [e for e in entries if API.search(e.get("url", ""))]
    print(f"# Capture digest: `{path.split('/')[-1]}`\n")
    print("| # | Method | Path | Status | ms |\n|---|---|---|---|---|")
    for i, e in enumerate(entries, 1):
        u = urlsplit(e["url"])
        print(f"| {i} | {e['method']} | `{u.netloc}{redact(u.path)}{'?' + redact(u.query) if u.query else ''}` | {e.get('status')} | {e.get('ms')} |")
    for i, e in enumerate(entries, 1):
        u = urlsplit(e["url"])
        print(f"\n## {i}. {e['method']} {u.path}\n")
        print(f"`{redact(e['url'])}` → **{e.get('status')}**\n")
        hdrs = {k: ("<redacted>" if SECRET_HEADERS.match(k) else v) for k, v in (e.get("reqHeaders") or {}).items()}
        if hdrs:
            print("Request headers: " + ", ".join(f"`{k}: {redact(str(v))}`" for k, v in hdrs.items()) + "\n")
        rb = pretty(redact(e.get("reqBody")))
        if rb:
            print("Request body:\n```json\n" + rb + "\n```\n")
        keep = {k: v for k, v in (e.get("resHeaders") or {}).items() if not SECRET_HEADERS.match(k) and k.lower() in {"content-type", "x-trace-id", "location", "retry-after", "www-authenticate"}}
        if keep:
            print("Response headers: " + ", ".join(f"`{k}: {v}`" for k, v in keep.items()) + "\n")
        sb = pretty(redact(e.get("resBody")))
        if sb:
            print("Response body:\n```json\n" + sb + "\n```")


if __name__ == "__main__":
    main(sys.argv[1])

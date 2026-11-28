#!/usr/bin/env python3
"""Index HARs so they can be searched without loading them whole, and pull out single entries.

    python3 -I tools/recon/web/har.py index tools/recon/captures/*.har  # writes <name>.index.jsonl next to each (skips up-to-date)
    python3 -I tools/recon/web/har.py show  tools/recon/captures/x.har 6      # one entry, bodies pretty-printed
    python3 -I tools/recon/web/har.py show  tools/recon/captures/x.har 6 res  # just the response body  (req | res | headers)
    python3 -I tools/recon/web/har.py show  tools/recon/captures/x.har 6 res token.accessTokenExpiresIn   # one field (dot path)

Nothing is redacted by default (decided 2026-11-27: test account, tools/recon/captures/ is gitignored); add --redact to
hide secrets with summarize.py's rules. Never copy raw output into tracked files.
Index format (JSON Lines):
  line 1   {"meta": ...}  source file, browser, entry counts per host, time range, endpoint summary
  line 2+  one API call each, sorted by start time; "n" is the entry's position in the HAR (stable, use it with show)
Fields: n, seq, t, ms, method, ep (endpoint template, ids → {id}), path, query, status, reqCT, reqLen, resCT,
resLen, auth (Authorization sent), hdr (notable request headers / values), req / res (body shapes: short strings
kept, long ones as "str(N)", numbers as their type, arrays as [first item shape, "×N"]), err (error fields when
status >= 400), trace (x-trace-id), setCookie.
Only API hosts (summarize.API) are indexed; other hosts are counted in meta.
"""
import importlib.util
import json
import re
import sys
from collections import Counter, defaultdict
from pathlib import Path
from urllib.parse import parse_qsl, urlsplit

_spec = importlib.util.spec_from_file_location("summarize", Path(__file__).with_name("summarize.py"))
S = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(S)

SECRET_KEY = re.compile(r"password|token|otp|code$|secret|phone|ephemeral", re.I)
ID_SEG = re.compile(r"^(\d+|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}|[0-9a-f]{24,})$", re.I)
NOTABLE_HDR = {"x-user-agent", "x-timezone-offset", "content-type", "accept-language", "x-device-id",
               "x-app-version", "api-version", "idempotency-key"}
PRESENCE_HDR = {"authorization", "x-turnstile-token", "f-sig", "cookie"}
SHORT = 40
SHAPE_CAP = 1500
REDACT = "--redact" in sys.argv


def red(s):
    return S.redact(s) if REDACT and s is not None else s


def shape(v, key=""):
    if isinstance(v, dict):
        return {k: shape(x, k) for k, x in v.items()}
    if isinstance(v, list):
        return [shape(v[0], key), f"×{len(v)}"] if v else []
    if isinstance(v, str):
        if REDACT and SECRET_KEY.search(key):
            return f"<redacted str({len(v)})>"
        return red(v) if len(v) <= SHORT else f"str({len(v)})"
    if isinstance(v, bool) or v is None:
        return v
    return type(v).__name__


def body_shape(text):
    if not text:
        return None
    try:
        s = json.dumps(shape(json.loads(text)), ensure_ascii=False, separators=(",", ":"))
    except Exception:
        return f"non-json({len(text)})"
    return json.loads(s) if len(s) <= SHAPE_CAP else s[:SHAPE_CAP] + "…(truncated, use show)"


def error_fields(text):
    try:
        d = json.loads(text or "")
    except Exception:
        return red((text or "")[:200]) or None
    if isinstance(d, dict):
        keep = {k: d[k] for k in ("type", "title", "status", "detail", "code", "errorCode", "message", "errors") if k in d}
        return json.loads(red(json.dumps(keep, ensure_ascii=False))) or None
    return None


def endpoint(path):
    return "/".join("{id}" if ID_SEG.match(seg) else seg for seg in path.split("/"))


def entries(har):
    return har["log"]["entries"]


def index_one(har_path):
    har = json.load(open(har_path, encoding="utf-8"))
    rows, hosts = [], Counter()
    for n, e in enumerate(entries(har), 1):
        rq, rs = e["request"], e["response"]
        u = urlsplit(rq["url"])
        hosts[u.netloc] += 1
        if not S.API.search(u.netloc):
            continue
        rh = {h["name"].lower(): h["value"] for h in rq.get("headers", [])}
        sh = {h["name"].lower(): h["value"] for h in rs.get("headers", [])}
        content = rs.get("content") or {}
        pd = rq.get("postData") or {}
        row = {
            "n": n, "t": e.get("startedDateTime"), "ms": round(e.get("time") or 0),
            "method": rq["method"], "ep": endpoint(u.path), "path": red(u.path),
            "query": {k: red(v) for k, v in parse_qsl(u.query)} or None,
            "status": rs["status"],
            "reqCT": pd.get("mimeType") or rh.get("content-type"), "reqLen": len(pd.get("text") or ""),
            "resCT": content.get("mimeType"), "resLen": len(content.get("text") or ""),
            "auth": "authorization" in rh,
            "hdr": {**{k: rh[k] for k in sorted(NOTABLE_HDR & rh.keys())},
                    **{k: ("<present>" if REDACT else rh[k]) for k in sorted(PRESENCE_HDR & rh.keys())}},
            "req": body_shape(pd.get("text")), "res": body_shape(content.get("text")),
            "err": error_fields(content.get("text")) if rs["status"] >= 400 else None,
            "trace": sh.get("x-trace-id"), "setCookie": "set-cookie" in sh,
        }
        rows.append({k: v for k, v in row.items() if v not in (None, {}, False) or k in ("auth", "status")})
    rows.sort(key=lambda r: r["t"] or "")
    eps = defaultdict(Counter)
    for i, r in enumerate(rows, 1):
        r["seq"] = i
        eps[f"{r['method']} {r['ep']}"][r["status"]] += 1
    times = [r["t"] for r in rows if r.get("t")]
    meta = {"meta": {
        "source": Path(har_path).name, "redacted": REDACT, "creator": har["log"].get("creator"), "entries": len(entries(har)),
        "apiEntries": len(rows), "hosts": dict(hosts), "from": min(times, default=None), "to": max(times, default=None),
        "endpoints": {k: dict(v) for k, v in sorted(eps.items())},
    }}
    out = Path(har_path).with_suffix(".index.jsonl")
    with open(out, "w", encoding="utf-8") as f:
        for r in [meta, *rows]:
            f.write(json.dumps(r, ensure_ascii=False, separators=(",", ":")) + "\n")
    return out, len(rows)


def cmd_index(paths, force=False):
    for p in paths:
        out = Path(p).with_suffix(".index.jsonl")
        if not force and out.exists() and out.stat().st_mtime >= Path(p).stat().st_mtime \
                and f'"redacted":{str(REDACT).lower()}' in out.open(encoding="utf-8").readline():
            print(f"up to date: {out}")
            continue
        out, k = index_one(p)
        print(f"indexed {k} API calls → {out}")


def dig(v, path):
    for part in filter(None, path.split(".")):
        v = v[int(part)] if isinstance(v, list) else v[part]
    return v


def cmd_show(har_path, n, part=None, field=None):
    e = entries(json.load(open(har_path, encoding="utf-8")))[int(n) - 1]
    x = next(S.from_har({"log": {"entries": [e]}}))
    if part in ("req", "res"):
        body = x["reqBody" if part == "req" else "resBody"]
        text = red(body)
        try:
            v = json.loads(text)
            if field:
                v = dig(v, field)
            print(json.dumps(v, indent=2, ensure_ascii=False))
        except ValueError:
            print(text)
        return
    hide = lambda h: {k: ("<redacted>" if REDACT and S.SECRET_HEADERS.match(k) else red(v)) for k, v in (h or {}).items()}
    print(f"#{n} {x['time']} {x['method']} {red(x['url'])} → {x['status']} ({x['ms']} ms)")
    print("request headers:", json.dumps(hide(x["reqHeaders"]), indent=2, ensure_ascii=False))
    print("response headers:", json.dumps(hide(x["resHeaders"]), indent=2, ensure_ascii=False))
    if part == "headers":
        return
    for label, body in (("request body", x["reqBody"]), ("response body", x["resBody"])):
        if body:
            print(f"{label}:\n{S.pretty(red(body))}")


if __name__ == "__main__":
    a = sys.argv[1:]
    if a[:1] == ["index"]:
        cmd_index([p for p in a[1:] if not p.startswith("--")], "--force" in a)
    elif a[:1] == ["show"] and len(a) >= 3:
        cmd_show(*[x for x in a[1:] if not x.startswith("--")][:4])
    else:
        sys.exit(__doc__)

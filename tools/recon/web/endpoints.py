# endpoints.py main.dart.js -> JSON list of {method,path,query,body,bodyFn,resFn,resKeys,fn}: every API call in the
# web build (dart2js). Matches minified dart2js names of build 26.12.1 (A.bf / .ba / A.c): after a new build, check a
# known call (e.g. /api/v1/sessions) is still found. See docs/RECON.md, "Reading the web app's code".
#   python3 -I tools/recon/web/endpoints.py tools/recon/work/web/<ver>/main.dart.js > tools/recon/work/web/<ver>/endpoints.json
import re, sys, json
t = open(sys.argv[1], encoding="utf-8").read()
defs = {}
for m in re.finditer(r'(?:^|[\n,{])([A-Za-z_$][\w$]*)\(a(?:,b)?\)\{', t):
    defs.setdefault(m.group(1), m.end())
def body(i, limit=20000):
    d, j, q = 1, i, None
    while j < len(t) and j < i + limit:
        c = t[j]
        if q:
            if c == "\\": j += 1
            elif c == q: q = None
        elif c in "\"'": q = c
        elif c == "{": d += 1
        elif c == "}":
            d -= 1
            if d == 0: return t[i:j]
        j += 1
    return t[i:i+limit]
def keys_of(fn, span=None):
    i = defs.get(fn)
    if i is None: return None
    out = []
    for k in re.findall(r'"([A-Za-z_][\w]*)"', body(i)):
        if k not in out: out.append(k)
    return out
res = []
for m in re.finditer(r'A\.bf\(null,[^;]{0,80}?"(GET|POST|PUT|DELETE|PATCH)",null,null\)', t):
    start = t.rfind("var $async$", 0, m.start())
    fn = re.match(r'var \$async\$([\w$]+)', t[start:]).group(1) if start >= 0 else "?"
    pre = t[start:m.start()]
    post = t[m.end():m.end()+1500]
    pm = re.search(r'\.ba\([\w$]+,((?:"[^"]*"|[\w$.]+)(?:\+(?:"[^"]*"|[\w$.()]+))*),([^,]+),', post)
    if not pm: continue
    path = "".join(p[1:-1] if p.startswith('"') else "{"+p+"}" for p in re.findall(r'"[^"]*"|[\w$.()]+', pm.group(1)))
    if not path.startswith("/"): continue
    q = re.findall(r'A\.c\(\[((?:"[\w]+",[^\]]*?)+)\]', pre)
    qkeys = sorted({k for blk in q for k in re.findall(r'"([A-Z][\w]*)"', blk)})
    bkeys = sorted({k for blk in q for k in re.findall(r'"([a-z][\w]*)"', blk)})
    bfn = re.findall(r'\.q\(0,A\.([\w$]+)\(', pre)
    after = t[m.end():m.end()+2500]
    rfn = re.findall(r'm\.b=A\.([\w$]+)\(|i=J\.aS\(i,new A\.([\w$]+)\(|\.b=A\.([\w$]+)\(h\)', after[:1500])
    rfn = [x for tup in rfn for x in tup if x][:1]
    res.append({"method": m.group(1), "path": path, "query": qkeys or None, "body": bkeys or None,
                "bodyFn": bfn[0] if bfn else None, "bodyKeys": keys_of(bfn[0]) if bfn else None,
                "resFn": rfn[0] if rfn else None, "resKeys": keys_of(rfn[0]) if rfn else None, "fn": fn})
json.dump(res, sys.stdout, indent=0)

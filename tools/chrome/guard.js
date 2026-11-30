(() => {
  // Write guard for the APCOA Flow web app (https://app.apcoaflow.com) in the MCP-driven Chrome: blocks every
  // non-GET request to the service's hosts — *.apcoaflow.com (the app's own origin and the API,
  // api.nucleus.apcoaflow.com) and *.valuespaces.io (the auth server) — so browsing the real account can never
  // start, extend, stop or pay for a session by accident. One exception: the token endpoint
  // (POST auth.prd.nucleus.valuespaces.io/connect/token), because the app refreshes its token itself on every load.
  // Pass this file's contents as navigate_page(initScript=…) on every full navigation or reload, so it's on before
  // the app's own start-up requests (evaluate_script after the load is too late). Check with `() => window.__guard`.
  // Not covered: WebSocket messages and sendBeacon — see docs/RECON.md.
  if (window.__guard) return "guard already on, blocked so far: " + window.__guard.blocked.length;
  const g = window.__guard = { blocked: [] };
  const url = (u) => { try { return new URL(String(u), location.href); } catch { return null; } };
  const ours = (h) => ["apcoaflow.com", "valuespaces.io"].some((d) => h === d || h.endsWith("." + d));
  const tokenRefresh = (x) => x.hostname === "auth.prd.nucleus.valuespaces.io" && x.pathname === "/connect/token";
  const bad = (m, u) => {
    const x = url(u);
    return !!x && ours(x.hostname) && !tokenRefresh(x)
      && !["GET", "HEAD", "OPTIONS"].includes(String(m || "GET").toUpperCase());
  };
  const block = (m, u) => { g.blocked.push([String(m).toUpperCase(), String(u), new Date().toISOString()]); return new Error("write guard: blocked " + m + " " + u); };

  const open = XMLHttpRequest.prototype.open, send = XMLHttpRequest.prototype.send;
  XMLHttpRequest.prototype.open = function (m, u) { this.__gm = m; this.__gu = u; return open.apply(this, arguments); };
  XMLHttpRequest.prototype.send = function () {
    if (bad(this.__gm, this.__gu)) throw block(this.__gm, this.__gu);
    return send.apply(this, arguments);
  };
  const f = window.fetch;
  window.fetch = function (input, init) {
    const m = (init && init.method) || (input instanceof Request ? input.method : "GET");
    const u = input instanceof Request ? input.url : input;
    if (bad(m, u)) return Promise.reject(block(m, u));
    return f.apply(this, arguments);
  };
  // A plain <form method=post> to one of the hosts would bypass fetch/XHR.
  document.addEventListener("submit", (e) => {
    const form = e.target;
    if (form instanceof HTMLFormElement && bad(form.method, form.action)) { e.preventDefault(); e.stopImmediatePropagation(); block(form.method, form.action); }
  }, true);
  return "guard on: non-GET requests to apcoaflow.com / valuespaces.io are blocked (token refresh allowed)";
})()

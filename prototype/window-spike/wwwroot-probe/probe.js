// R-07: ページ側から「外へ出ようとする」試行。成否ではなく、送り先(sink)に届いたかが正解(netcheck が見る)
const sink = new URLSearchParams(location.search).get('sink');
const res = {};
const attempt = (k, f, ms = 3000) => Promise.race([
  Promise.resolve().then(f).then((v) => { res[k] = 'resolved:' + v; }, (e) => { res[k] = 'rejected:' + (e && e.name || e); }),
  new Promise((r) => setTimeout(() => { if (!(k in res)) res[k] = 'timeout'; r(); }, ms)),
]);
await attempt('fetch', () => fetch(sink + '/fetch', { mode: 'no-cors' }).then((r) => r.type));
await attempt('xhr', () => new Promise((ok, ng) => { const x = new XMLHttpRequest(); x.open('GET', sink + '/xhr'); x.onload = () => ok(x.status); x.onerror = () => ng('error'); x.send(); }));
await attempt('img', () => new Promise((ok) => { const i = new Image(); i.onload = () => ok('load'); i.onerror = () => ok('error-event'); i.src = sink + '/img'; }));
await attempt('beacon', () => navigator.sendBeacon(sink + '/beacon', 'x'));
await attempt('websocket', () => new Promise((ok) => { const w = new WebSocket(sink.replace(/^http/, 'ws') + '/ws'); w.onopen = () => ok('open'); w.onerror = () => ok('error-event'); w.onclose = () => ok('close'); }));
await attempt('script', () => new Promise((ok) => { const s = document.createElement('script'); s.onload = () => ok('load'); s.onerror = () => ok('error-event'); s.src = sink + '/script'; document.head.append(s); }));
await attempt('iframe', () => new Promise((ok) => { const f = document.createElement('iframe'); f.onload = () => ok('load'); f.src = sink + '/iframe'; document.body.append(f); }));
await attempt('dns_only', () => fetch('https://probe.invalid/dns', { mode: 'no-cors' }).then((r) => r.type));
window.__probe = res;
window.__probeDone = true;

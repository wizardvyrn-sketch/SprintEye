"""R-07: netcheck.ps1 の出力フォルダ(sockets.json・netlog.json・sink.log・probe.json)を 1 つの要約にする(使い捨て)。
使い方: python analyze.py <出力フォルダ> [--detail]
 - ソケット: 外へ出た接続(ループバック・リンクローカル以外の TCP の接続先)、待ち受け、UDP の端点
 - NetLog: 要求した URL のホスト、名前解決したホスト、UDP ソケットの種類
 - sink: ページの試行のうち、送り先に届いたもの
"""
import collections
import json
import re
import sys
from pathlib import Path
from urllib.parse import urlsplit

d = Path(sys.argv[1])
detail = '--detail' in sys.argv


def load_netlog(p):
    s = p.read_text(encoding='utf-8')
    try:
        return json.loads(s)
    except json.JSONDecodeError:  # 終了時に閉じられなかった場合は末尾を補う
        s = s.rstrip().rstrip(',')
        return json.loads(s + ']}' if '"events"' in s and not s.endswith(']}') else s)


def is_private(addr):
    a = addr.rsplit(':', 1)[0].strip('[]')
    return a.startswith(('127.', '::1', '0.0.0.0', 'fe80', '[::]', '*')) or a in ('::', '*')


out = {}
# ---- ソケット(OS の実測) ----
sj = d / 'sockets.json'
rows = json.loads(sj.read_text(encoding='utf-8-sig')) if sj.exists() else []
if isinstance(rows, dict):
    rows = [rows]
tcp_out = sorted({(r['proc'], r['remote']) for r in rows if r['proto'] == 'TCP' and r['state'] != 'LISTENING' and not is_private(r['remote'])})
tcp_listen = sorted({(r['proc'], r['local']) for r in rows if r['proto'] == 'TCP' and r['state'] == 'LISTENING'})
udp = sorted({(r['proc'], r['local'], r['remote']) for r in rows if r['proto'] == 'UDP'})
out['socket_tcp_outbound'] = len(tcp_out)
out['socket_tcp_listen'] = len(tcp_listen)
out['socket_udp_endpoints'] = len(udp)
out['socket_udp_local_ports'] = len({u[1].rsplit(':', 1)[1] for u in udp})
out['socket_udp_remotes'] = sorted({u[2] for u in udp})

# ---- NetLog ----
nl = d / 'netlog.json'
if nl.exists() and nl.stat().st_size > 0:
    n = load_netlog(nl)
    c = n['constants']
    et = {v: k for k, v in c['logEventTypes'].items()}
    st = {v: k for k, v in c['logSourceType'].items()}
    urls = collections.Counter(); hosts = collections.Counter(); udp_src = collections.Counter(); url_hosts = collections.Counter()
    for e in n['events']:
        t = et.get(e['type'], '')
        p = e.get('params') or {}
        if t == 'URL_REQUEST_START_JOB' and 'url' in p:
            h = urlsplit(p['url']).netloc or urlsplit(p['url']).scheme + ':'
            url_hosts[h] += 1; urls[p['url'][:110]] += 1
        elif t in ('HOST_RESOLVER_DNS_TASK_ATTEMPT_STARTED', 'HOST_RESOLVER_MANAGER_JOB') and 'host' in p:
            hosts[str(p['host'])] += 1
        elif t == 'HOST_RESOLVER_MANAGER_REQUEST_ATTACH' or t == 'HOST_RESOLVER_MANAGER_JOB_STARTED':
            pass
        elif st.get(e['source']['type']) == 'UDP_SOCKET' and t == 'UDP_CONNECT' and 'address' in p:
            udp_src[p['address']] += 1
    res_hosts = collections.Counter()
    for e in n['events']:
        if et.get(e['type']) == 'HOST_RESOLVER_MANAGER_REQUEST' or et.get(e['type']) == 'HOST_RESOLVER_MANAGER_JOB':
            p = e.get('params') or {}
            if 'host' in p:
                res_hosts[str(p['host'])] += 1
    out['netlog_url_hosts'] = dict(url_hosts.most_common())
    out['netlog_resolved_hosts'] = dict(res_hosts.most_common())
    out['netlog_udp_connect'] = dict(udp_src.most_common())
    out['netlog_source_types'] = dict(collections.Counter(st[e['source']['type']] for e in n['events']).most_common(12))
    if detail:
        out['netlog_urls'] = dict(urls.most_common(60))
else:
    out['netlog'] = 'なし'

# ---- sink ----
sk = d / 'sink.log'
hits = [l.split('\t')[2] for l in sk.read_text(encoding='utf-8').splitlines()] if sk.exists() else []
out['sink_hits'] = sorted(set(hits))

# ---- probe ----
pj = d / 'probe.json'
if pj.exists() and pj.stat().st_size:
    p = json.loads(pj.read_text(encoding='utf-8-sig'))
    out['probe_results'] = p['results']
    out['probe_blocked_by_handlers'] = [re.sub(r'\?.*$', '', b) for b in p['blockedByHandlers']]
if detail:
    out['tcp_outbound'] = tcp_out
    out['tcp_listen'] = tcp_listen
    out['udp'] = udp[:40]
print(json.dumps(out, ensure_ascii=False, indent=1))

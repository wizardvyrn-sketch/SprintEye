"""R-07 の送り先(sink)。ループバックの 1 ポートで待ち受け、届いた要求の path を 1 行ずつファイルに書く。
「外へ出ようとした要求が実際に届いたか」の正解を取るための使い捨て。標準ライブラリのみ。
使い方: python sink.py <ポート> <ログファイル>
"""
import sys
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

port, logfile = int(sys.argv[1]), sys.argv[2]


class H(BaseHTTPRequestHandler):
    def _hit(self):
        with open(logfile, "a", encoding="utf-8") as f:
            f.write(f"{time.time():.3f}\t{self.command}\t{self.path}\t{self.headers.get('Upgrade', '')}\n")
        body = b"ok"
        self.send_response(200)
        self.send_header("Content-Type", "text/plain")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    do_GET = do_POST = do_HEAD = do_OPTIONS = _hit

    def log_message(self, *a):
        pass


bind = sys.argv[3] if len(sys.argv) > 3 else "127.0.0.1"
ThreadingHTTPServer((bind, port), H).serve_forever()

# A stand-in for a monitoring system's health check, for the demo's `apm` profile (docker-compose.demo.yml). It answers
#   GET /v1/services/<id>/health  ->  {"status": "up"} or {"status": "down"}
# from replay.csv, the same file the app reads in replay mode, played from when this server started and looping when it
# ends. It wants an `Authorization: Bearer <key>` header when APM_KEY is set. Standard library only; not for real use.
import csv, http.server, json, os, time

HERE = os.path.dirname(os.path.abspath(__file__))
KEY = os.environ.get("APM_KEY", "")
SPEED = float(os.environ.get("APM_SPEED", "1"))
STARTED = time.monotonic()
ROWS = {}
with open(os.path.join(HERE, "replay.csv"), newline="", encoding="utf-8") as f:
    for row in csv.DictReader(f):
        ROWS.setdefault(row["path"], []).append((float(row["at_seconds"]), row["body"]))
PERIOD = max(at for rows in ROWS.values() for at, _ in rows) + 10


class Handler(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        if KEY and self.headers.get("Authorization") != f"Bearer {KEY}":
            return self.reply(401, {"error": "unauthorized"})
        rows = ROWS.get(self.path.split("?")[0])
        if not rows:
            return self.reply(404, {"error": "not found"})
        now = ((time.monotonic() - STARTED) * SPEED) % PERIOD
        body = next((b for at, b in reversed(rows) if at <= now), None)
        if body is None:
            return self.reply(404, {"error": "not found"})
        self.reply(200, json.loads(body))

    def reply(self, status, payload):
        data = json.dumps(payload).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, *args):
        pass


http.server.ThreadingHTTPServer(("0.0.0.0", 8081), Handler).serve_forever()

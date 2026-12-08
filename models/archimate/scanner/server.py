# A stand-in for a vulnerability scanner, for the demo's `apm` profile (docker-compose.demo.yml). It is awkward on purpose,
# in ways that settings alone can't deal with, so it needs the code in Core/Refresh/Examples (docs/refresh-sources.md):
#   POST /oauth/token  {"client_id": "...", "client_secret": "..."}  ->  {"access_token": "...", "expires_in": 60}
#   GET  /v1/applications/<id>/findings?page=1   with Authorization: Bearer <token>
#        ->  {"findings": [{"id": "...", "severity": "high", "status": "open"}], "next_page": 2 or null}
# A token expires, findings come in pages, and no field says how bad things are. The pages come from replay.csv, the same file
# the app reads in replay mode, played from when this server started and looping when it ends. Standard library only; not
# for real use.
import csv, http.server, json, os, secrets, time

HERE = os.path.dirname(os.path.abspath(__file__))
CLIENT_ID = os.environ.get("SCANNER_CLIENT_ID", "linkbase-demo")
CLIENT_SECRET = os.environ.get("SCANNER_CLIENT_SECRET", "")
TOKEN_SECONDS = int(os.environ.get("SCANNER_TOKEN_SECONDS", "60"))
SPEED = float(os.environ.get("SCANNER_SPEED", "1"))
STARTED = time.monotonic()
TOKENS = {}
ROWS = {}
with open(os.path.join(HERE, "replay.csv"), newline="", encoding="utf-8") as f:
    for row in csv.DictReader(f):
        ROWS.setdefault(row["path"], []).append((float(row["at_seconds"]), row["body"]))
PERIOD = max(at for rows in ROWS.values() for at, _ in rows) + 10


class Handler(http.server.BaseHTTPRequestHandler):
    def do_POST(self):
        if self.path != "/oauth/token":
            return self.reply(404, {"error": "not found"})
        try:
            sent = json.loads(self.rfile.read(int(self.headers.get("Content-Length", "0"))))
            given = sent["client_secret"]
            known = sent["client_id"] == CLIENT_ID and secrets.compare_digest(given.encode(), CLIENT_SECRET.encode())
        except (ValueError, KeyError, TypeError, AttributeError):
            return self.reply(400, {"error": "bad request"})
        if not known:
            return self.reply(401, {"error": "unauthorized"})
        for old, expires in list(TOKENS.items()):
            if expires < time.monotonic():
                TOKENS.pop(old, None)
        token = secrets.token_urlsafe(24)
        TOKENS[token] = time.monotonic() + TOKEN_SECONDS
        self.reply(200, {"access_token": token, "expires_in": TOKEN_SECONDS})

    def do_GET(self):
        token = self.headers.get("Authorization", "").removeprefix("Bearer ")
        if TOKENS.get(token, 0) < time.monotonic():
            return self.reply(401, {"error": "unauthorized"})
        now = ((time.monotonic() - STARTED) * SPEED) % PERIOD
        body = next((b for at, b in reversed(ROWS.get(self.path, [])) if at <= now), None)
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


http.server.ThreadingHTTPServer(("0.0.0.0", 8082), Handler).serve_forever()

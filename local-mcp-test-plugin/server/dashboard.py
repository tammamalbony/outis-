from __future__ import annotations

import hashlib
import json
import os
import re
import sqlite3
import subprocess
import tempfile
import sys
import threading
import time
from datetime import datetime, timedelta, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, urlparse

import server as mcp_server
import workflow
import orchestrator
import test_repository_run

HOST = "127.0.0.1"
PORT = int(os.environ.get("LOCAL_MCP_DASHBOARD_PORT", "8765"))
DB = mcp_server.database_path
DATA_TABLE_COLUMNS = {
    "event_queue": ("event_id", "data_json", "created_at", "processed", "delivery_status"),
    "subscriptions": ("id", "name", "arguments_json", "url", "secret", "expires_at", "active"),
    "messages": ("id", "message", "received_at"),
    "activity": ("id", "occurred_at", "action", "detail"),
    "extension_inbox": ("id", "kind", "name", "payload_json", "created_at"),
    "extension_outbox": ("id", "kind", "name", "payload_json", "created_at", "acknowledged"),
}


def connect() -> sqlite3.Connection:
    db = sqlite3.connect(DB, timeout=10)
    db.row_factory = sqlite3.Row
    return db


def check_mcp_plugin() -> dict:
    """Probe the bundled stdio plugin using an isolated store."""
    batch_id = "readiness-check"
    title = "AgentSync readiness A0"
    task = {"id": "check-1", "prompt": "Validate the isolated workflow handoff."}
    requests = [
        {"id": 1, "method": "initialize", "params": {
            "protocolVersion": mcp_server.PROTOCOL_VERSION,
            "capabilities": {}, "clientInfo": {"name": "AgentSync readiness", "version": "1"},
        }},
        {"method": "notifications/initialized"},
        {"id": 2, "method": "tools/list"},
        {"id": 3, "method": "tools/call", "params": {"name": "ping", "arguments": {}}},
        {"id": 4, "method": "tools/call", "params": {"name": "get_a0_task", "arguments": {"chat_name": title}}},
        {"id": 5, "method": "tools/call", "params": {"name": "confirm_a0_repository_ready", "arguments": {
            "chat_name": title, "confirmation": "Isolated readiness fixture",
        }}},
        {"id": 6, "method": "tools/call", "params": {"name": "get_a0_task", "arguments": {"chat_name": title}}},
    ]
    payload = "".join(json.dumps({"jsonrpc": "2.0", **request}) + "\n" for request in requests)
    try:
        with tempfile.TemporaryDirectory(prefix="agentsync-readiness-") as isolated:
            fixture = Path(isolated) / "LocalMcpTest" / "events.sqlite3"
            fixture.parent.mkdir()
            workflow.import_batch(fixture, {
                "batch_id": batch_id, "files": [{"name": "readiness.md", "content": task["prompt"]}],
                "tasks": [task], "desktop_chats": {"A0": title},
            })
            if workflow.pending_desktop_chats(fixture) != [{"batch_id": batch_id, "agent_id": "A0", "name": title}]:
                return {"passed": False, "detail": "The test batch did not produce the expected Desktop handoff."}
            workflow.acknowledge_desktop_chat(fixture, {
                "batch_id": batch_id, "agent_id": "A0", "name": title, "initialization_confirmed": True,
            })
            process = subprocess.run(
                [sys.executable, str(Path(__file__).with_name("server.py"))],
                input=payload, capture_output=True, text=True, encoding="utf-8", timeout=4,
                env={**os.environ, "LOCALAPPDATA": isolated, "PYTHONIOENCODING": "utf-8"},
            )
        if process.returncode:
            return {"passed": False, "detail": f"MCP process exited with code {process.returncode}."}
        replies = {reply["id"]: reply.get("result", {})
                   for line in process.stdout.splitlines() if line.strip()
                   if "id" in (reply := json.loads(line))}
        identity = replies.get(1, {}).get("serverInfo", {}).get("name")
        tools = {tool.get("name") for tool in replies.get(2, {}).get("tools", [])}
        ping = replies.get(3, {})
        if identity != mcp_server.SERVER_NAME or not {"ping", "get_a0_task", "confirm_a0_repository_ready"} <= tools or (
            ping.get("isError") or not any(item.get("text", "").startswith("pong") for item in ping.get("content", []))
        ):
            return {"passed": False, "detail": "MCP did not return the expected identity, workflow tools, and ping reply."}

        def tool_payload(request_id: int) -> dict:
            reply = replies.get(request_id, {})
            content = reply.get("content", [])
            return json.loads(content[0].get("text", "{}")) if content and not reply.get("isError") else {}

        if (tool_payload(4).get("state") != "awaiting_repository_confirmation" or
            tool_payload(5).get("state") != "repository_ready" or
            tool_payload(6) != {"batch_id": batch_id, "state": "task_available", "task": task}):
            return {"passed": False, "detail": "MCP did not verify the expected A0 task release and repository confirmation."}
        return {"passed": True, "detail": "Bundled MCP initialized and replied to ping. The isolated batch passed Desktop registration, repository confirmation, and exact task release."}
    except subprocess.TimeoutExpired:
        return {"passed": False, "detail": "Bundled MCP did not respond within four seconds."}
    except (OSError, ValueError, TypeError, AttributeError, sqlite3.Error):
        return {"passed": False, "detail": "Bundled MCP could not start or returned invalid protocol data."}


def latest_mcp_heartbeat(db: sqlite3.Connection) -> str | None:
    row = db.execute(
        "SELECT occurred_at FROM activity WHERE action=? ORDER BY id DESC LIMIT 1",
        ("server_heartbeat",),
    ).fetchone()
    return row["occurred_at"] if row else None

def backup_current_database() -> Path:
    export_dir = Path(os.environ.get("LOCAL_MCP_EXPORT_DIR", DB.parent / "exports"))
    export_dir.mkdir(parents=True, exist_ok=True)
    target = export_dir / "events.sqlite3"
    with sqlite3.connect(DB, timeout=10) as source, sqlite3.connect(target, timeout=10) as destination:
        source.backup(destination)
    return target


def export_payload() -> dict:
    with connect() as db:
        tables = {
            name: [dict(row) for row in db.execute(f"SELECT {','.join(columns)} FROM {name} ORDER BY rowid")]
            for name, columns in DATA_TABLE_COLUMNS.items()
        }
    return {"format": "local-mcp-test-data", "version": 1, "exported_at": datetime.now(timezone.utc).isoformat(), "tables": tables}


def import_payload(payload: object) -> None:
    if not isinstance(payload, dict) or payload.get("format") != "local-mcp-test-data" or payload.get("version") != 1:
        raise ValueError("Choose a Local MCP Test JSON export (format version 1).")
    tables = payload.get("tables")
    if not isinstance(tables, dict) or set(tables) != set(DATA_TABLE_COLUMNS):
        raise ValueError("The import file is missing required data tables or contains unsupported fields.")
    total_rows = 0
    for name, columns in DATA_TABLE_COLUMNS.items():
        rows = tables[name]
        if not isinstance(rows, list):
            raise ValueError(f"Table {name} must contain a list of rows.")
        total_rows += len(rows)
        if total_rows > 100_000:
            raise ValueError("The import contains too many rows (maximum 100,000).")
        for row in rows:
            if not isinstance(row, dict) or set(row) != set(columns):
                raise ValueError(f"A row in {name} does not match the expected export format.")
            if any(value is not None and not isinstance(value, (str, int, float, bool)) for value in row.values()):
                raise ValueError(f"A row in {name} contains an unsupported value.")

    with connect() as db:
        db.execute("BEGIN IMMEDIATE")
        for name, columns in DATA_TABLE_COLUMNS.items():
            db.execute(f"DELETE FROM {name}")
            placeholders = ",".join("?" for _ in columns)
            column_sql = ",".join(columns)
            rows = [tuple(row[column] for column in columns) for row in tables[name]]
            if rows:
                db.executemany(f"INSERT INTO {name} ({column_sql}) VALUES ({placeholders})", rows)
        db.commit()
    mcp_server.record_activity("data_imported", f"Imported {total_rows} rows")


class Handler(BaseHTTPRequestHandler):
    desktop_contact: datetime | None = None
    def log_message(self, _format: str, *_args: object) -> None:
        return

    def detector_snapshot(self) -> list[dict[str, object]]:
        with orchestrator.transaction(DB) as db:
            rows = db.execute("""SELECT c.id,c.kind,d.observed,d.body FROM v2_clients c
                JOIN v2_detector_status d ON d.client_id=c.id WHERE c.revoked=0 ORDER BY c.kind,c.id""").fetchall()
            return [{"clientId": row["id"], "kind": row["kind"], "observedAt": row["observed"],
                     "state": json.loads(row["body"])} for row in rows]

    def stream_detectors(self) -> None:
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream; charset=utf-8")
        self.send_header("Cache-Control", "no-cache, no-transform")
        self.send_header("X-Accel-Buffering", "no")
        self.end_headers()
        previous: str | None = None
        last_keepalive = time.monotonic()
        try:
            self.wfile.write(b"retry: 1000\n\n")
            self.wfile.flush()
            while True:
                payload = json.dumps({"detectors": self.detector_snapshot()}, ensure_ascii=False, separators=(",", ":"))
                if payload != previous:
                    self.wfile.write(("event: detectors\ndata: " + payload + "\n\n").encode("utf-8"))
                    self.wfile.flush()
                    previous = payload
                    last_keepalive = time.monotonic()
                elif time.monotonic() - last_keepalive >= 10:
                    self.wfile.write(b": keep-alive\n\n")
                    self.wfile.flush()
                    last_keepalive = time.monotonic()
                threading.Event().wait(0.5)
        except (BrokenPipeError, ConnectionResetError, OSError):
            return

    def send_json(self, code: int, data: dict, download_filename: str | None = None) -> None:
        body = json.dumps(data, ensure_ascii=False).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Cache-Control", "no-store")
        if download_filename:
            self.send_header("Content-Disposition", f'attachment; filename="{download_filename}"')
        origin = self.headers.get("Origin", "")
        if self.is_extension_origin(origin):
            self.send_header("Access-Control-Allow-Origin", origin)
            self.send_header("Vary", "Origin")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    @staticmethod
    def is_extension_origin(origin: str) -> bool:
        parsed = urlparse(origin)
        return parsed.scheme == "chrome-extension" and bool(re.fullmatch(r"[a-p]{32}", parsed.hostname or ""))

    def local_host(self) -> bool:
        return self.headers.get("Host", "").split(":", 1)[0].lower() in ("127.0.0.1", "localhost")

    def extension_token(self) -> str | None:
        origin = self.headers.get("Origin", "")
        authorization = self.headers.get("Authorization", "")
        # Chromium can omit Origin on a privileged extension GET. The paired bearer still authenticates it.
        if (origin and not self.is_extension_origin(origin)) or not authorization.startswith("Bearer "):
            return None
        return authorization[7:].strip()

    def do_OPTIONS(self) -> None:
        origin = self.headers.get("Origin", "")
        if not self.local_host() or not self.is_extension_origin(origin):
            self.send_response(403)
            self.end_headers()
            return
        self.send_response(204)
        self.send_header("Access-Control-Allow-Origin", origin)
        self.send_header("Access-Control-Allow-Methods", "GET, POST, OPTIONS")
        self.send_header("Access-Control-Allow-Headers", "Authorization, Content-Type")
        self.send_header("Access-Control-Max-Age", "600")
        self.send_header("Vary", "Origin")
        self.end_headers()

    def do_GET(self) -> None:
        path = urlparse(self.path).path
        if path == "/api/workflow/desktop/chats":
            if not self.local_host() or self.headers.get("Origin") or self.headers.get("Sec-Fetch-Site"):
                self.send_json(403, {"error": "Desktop workflow requires a local application"})
                return
            self.send_json(200, {"commands": workflow.pending_desktop_chats(DB)})
            return
        if path == "/":
            body = Path(__file__).with_name("dashboard.html").read_bytes()
            self.send_response(200)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.send_header("Cache-Control", "no-store")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)
            return
        if not self.local_host():
            self.send_json(403, {"error": "local requests only"})
            return
        if path == "/api/workflow-test/detectors":
            origin = self.headers.get("Origin", "")
            if origin and origin != f"http://{self.headers.get('Host')}":
                self.send_json(403, {"error": "local dashboard only"})
                return
            self.send_json(200, {"detectors": self.detector_snapshot()})
            return
        if path == "/api/workflow-test/detectors/events":
            origin = self.headers.get("Origin", "")
            if origin and origin != f"http://{self.headers.get('Host')}":
                self.send_json(403, {"error": "local dashboard only"})
                return
            self.stream_detectors()
            return
        if path == "/agentsync-logo.png":
            body = Path(__file__).with_name("agentsync-logo.png").read_bytes()
            self.send_response(200)
            self.send_header("Content-Type", "image/png")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)
            return
        if path == "/api/diagnostics/status":
            nonce = parse_qs(urlparse(self.path).query).get("nonce", [""])[0]
            if not re.fullmatch(r"[a-f0-9]{32}", nonce):
                self.send_json(400, {"error": "invalid diagnostics nonce"})
                return
            with connect() as db:
                extension = db.execute("SELECT COUNT(*) AS paired,MAX(last_seen) AS last_seen,MAX(heartbeat_at) AS heartbeat_at FROM extension_sessions").fetchone()
                mcp_heartbeat = latest_mcp_heartbeat(db)
                probe = db.execute("SELECT acknowledged FROM extension_outbox WHERE name=? AND kind=?", (nonce, "connection-check")).fetchone()
            self.send_json(200, {"name": mcp_server.SERVER_NAME, "nonce": nonce,
                "mcp_last_seen": mcp_heartbeat,
                "desktop_last_seen": Handler.desktop_contact.isoformat() if Handler.desktop_contact else None,
                "paired": bool(extension and extension["paired"]),
                "extension_last_seen": extension["last_seen"] if extension else None,
                "extension_heartbeat_at": extension["heartbeat_at"] if extension else None,
                "probe": ("acknowledged" if probe["acknowledged"] else "waiting") if probe else None})
            return
        if path == "/api/data/export":
            data = export_payload()
            timestamp = datetime.now().strftime("%Y%m%d-%H%M%S")
            filename = f"local-mcp-test-export-{timestamp}.json"
            export_dir = Path(os.environ.get("LOCAL_MCP_EXPORT_DIR", DB.parent / "exports"))
            export_dir.mkdir(parents=True, exist_ok=True)
            backup_current_database()
            export_path = export_dir / filename
            temp_path = export_path.with_suffix(export_path.suffix + ".tmp")
            temp_path.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")
            os.replace(temp_path, export_path)
            self.send_json(200, data, filename)
            return
        if path == "/api/bridge/pairing-code":
            origin = self.headers.get("Origin", "")
            if origin and origin not in ("http://127.0.0.1:8765", "http://localhost:8765"):
                self.send_json(403, {"error": "pairing code is available from the local dashboard only"})
                return
            self.send_json(200, mcp_server.extension_pairing_info())
            return
        if path == "/api/extension/outbox":
            token = self.extension_token()
            if not token or not mcp_server.authorize_extension(token):
                self.send_json(401, {"error": "extension is not paired"})
                return
            with connect() as db:
                rows = db.execute("SELECT id,kind,name,payload_json,created_at FROM extension_outbox WHERE acknowledged=0 AND (kind!='connection-check' OR julianday(created_at)>julianday('now','-2 minutes')) ORDER BY id LIMIT 100").fetchall()
            items = [{"id": r[0], "kind": r[1], "name": r[2], "payload": json.loads(r[3]), "created_at": r[4]} for r in rows]
            self.send_json(200, {"items": items})
            return
        if path == "/api/data/reset-generation":
            origin = self.headers.get("Origin", "")
            if origin and not self.is_extension_origin(origin):
                self.send_json(403, {"error": "Local AgentSync client required"})
                return
            with connect() as db:
                exists = db.execute("SELECT 1 FROM sqlite_master WHERE name='data_reset_generation'").fetchone()
                row = db.execute("SELECT generation FROM data_reset_generation WHERE id=1").fetchone() if exists else None
            self.send_json(200, {"generation": row[0] if row else None})
            return
        if path == "/api/local-workflows":
            origin = self.headers.get("Origin", "")
            if not self.local_host() or (origin and origin != f"http://{self.headers.get('Host')}"):
                self.send_json(403, {"error": "Workflows are available from the local dashboard only"})
                return
            try:
                self.send_json(200, {"workflows": orchestrator.dashboard_workflows(DB)})
            except sqlite3.Error:
                self.send_json(503, {"error": "Workflow state unavailable"})
            return
        if path == "/api/workflow-test/options":
            origin = self.headers.get("Origin", "")
            if origin and origin != f"http://{self.headers.get('Host')}":
                self.send_json(403, {"error": "Local dashboard only"})
                return
            try:
                self.send_json(200, orchestrator.dashboard_test_options(DB))
            except sqlite3.Error:
                self.send_json(503, {"error": "Test options unavailable"})
            return
        if path == "/api/extension-registrations":
            origin = self.headers.get("Origin", "")
            if not self.local_host() or (origin and origin != f"http://{self.headers.get('Host')}"):
                self.send_json(403, {"error": "registrations are available from the local dashboard only"})
                return
            with connect() as db:
                extensions = [dict(row) for row in db.execute("""SELECT r.installation_id,r.extension_id,r.version,
                    r.paired_at,r.last_seen AS last_seen,r.heartbeat_at,r.diagnostic_at,s.installation_id IS NOT NULL AS active
                    FROM extension_registrations r LEFT JOIN extension_sessions s USING (installation_id)
                    UNION ALL SELECT NULLIF(s.installation_id,''),NULL,NULL,s.paired_at,s.last_seen,s.heartbeat_at,NULL,1
                    FROM extension_sessions s LEFT JOIN extension_registrations r USING (installation_id)
                    WHERE r.installation_id IS NULL ORDER BY last_seen DESC""")]
            for row in extensions:
                row["active"] = bool(row["active"])
            self.send_json(200, {"extensions": extensions})
            return
        if path != "/api/status":
            self.send_json(404, {"error": "not found"})
            return
        now = datetime.now(timezone.utc)
        with connect() as db:
            state = db.execute("SELECT started_at FROM server_state WHERE id=1").fetchone()
            mcp_heartbeat = latest_mcp_heartbeat(db)
            message = db.execute("SELECT message,received_at FROM messages WHERE id=1").fetchone()
            activity = db.execute("SELECT occurred_at,action,detail FROM activity WHERE action!='server_heartbeat' ORDER BY id DESC LIMIT 15").fetchall()
            event_counts = {r[0]: r[1] for r in db.execute("SELECT delivery_status,COUNT(*) FROM event_queue GROUP BY delivery_status")}
            active_subs = db.execute("SELECT COUNT(*) FROM subscriptions WHERE active=1 AND expires_at>?", (now.isoformat(),)).fetchone()[0]
            extension_auth = db.execute("SELECT COUNT(*),MAX(paired_at),MAX(last_seen),MAX(heartbeat_at) FROM extension_sessions").fetchone()
            extension_pending = db.execute("SELECT COUNT(*) FROM extension_outbox WHERE acknowledged=0").fetchone()[0]
            extension_received = db.execute("SELECT COUNT(*) FROM extension_inbox").fetchone()[0]
        online = False
        if mcp_heartbeat:
            try:
                online = 0 <= (now - datetime.fromisoformat(mcp_heartbeat)).total_seconds() < 15
            except (ValueError, TypeError):
                pass
        activity_items = [{"time": r["occurred_at"], "action": r["action"], "detail": r["detail"]} for r in activity]
        self.send_json(200, {
            "server": {"online": online, "started_at": state["started_at"] if state else None, "last_seen": mcp_heartbeat},
            "desktop": {"last_seen": Handler.desktop_contact.isoformat() if Handler.desktop_contact else None},
            "message": dict(message) if message else None,
            "events": {"pending": event_counts.get("pending", 0), "delivered": event_counts.get("delivered", 0), "failed": event_counts.get("failed", 0), "no_subscribers": event_counts.get("no_subscribers", 0), "unknown": event_counts.get("unknown", 0)},
            "subscriptions": {"active": active_subs},
            "extension": {"paired": bool(extension_auth and extension_auth[0]), "paired_at": extension_auth[1] if extension_auth else None, "last_seen": extension_auth[2] if extension_auth else None, "heartbeat_at": extension_auth[3] if extension_auth else None, "pending_outbound": extension_pending, "received_items": extension_received},
            "activity": activity_items,
        })

    def handle_v2(self, path: str) -> None:
        origin = self.headers.get("Origin", "")
        if origin and not self.is_extension_origin(origin):
            self.send_json(403, {"ok": False, "error": {"code": "FORBIDDEN", "path": "origin", "message": "Local application required"}})
            return
        def fail(code, name, field, message):
            self.send_json(code, {"ok": False, "error": {"code": name, "path": field, "message": message}})
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if length < 0 or length > 300 * 1024:
                fail(413, "REQUEST_SIZE", "$", "Invalid request size")
                return
            if self.headers.get("Transfer-Encoding"):
                fail(400, "INVALID", "$", "Transfer encoding not supported")
                return
            if self.headers.get("Content-Type", "").split(";")[0].strip().lower() != "application/json":
                fail(415, "INVALID", "$", "Expected application/json")
                return
            raw = self.rfile.read(length)
            if len(raw) != length:
                fail(400, "INVALID", "$", "Incomplete body")
                return
            def unique_pairs(pairs):
                result = {}
                for key, value in pairs:
                    if key in result:
                        raise ValueError("Duplicate JSON field")
                    result[key] = value
                return result
            payload = json.loads(raw, object_pairs_hook=unique_pairs)
            operation = path.removeprefix("/api/v2/")
            if operation == "register_paired_extension":
                if not self.is_extension_origin(origin):
                    fail(403, "FORBIDDEN", "origin", "Chrome extension origin required")
                    return
                result = orchestrator.register_paired_extension(DB, payload, self.extension_token(), urlparse(origin).hostname)
            else:
                result = orchestrator.dispatch(DB, operation, payload, self.extension_token())
            self.send_json(200, result)
        except orchestrator.Rejected as error:
            self.send_json(error.status, {"ok": False, "error": error.error})
        except (ValueError, TypeError, OverflowError, RecursionError):
            fail(400, "INVALID", "$", "Invalid request")
        except (sqlite3.Error, RuntimeError):
            fail(503, "UNAVAILABLE", "$", "Server state unavailable")

    def repository_test(self, payload) -> None:
        action = payload.get("action") if isinstance(payload, dict) else None
        run = payload.get("run") if isinstance(payload, dict) else None
        if action == "start":
            desktop = Handler.desktop_contact
            if desktop is None or datetime.now(timezone.utc) - desktop > timedelta(seconds=20):
                self.send_json(409, {"error": "Open AgentSync Desktop and wait for its server connection before starting the test."})
                return
            plugin = check_mcp_plugin()
            if not plugin.get("passed"):
                self.send_json(409, {"error": plugin["detail"]})
                return
            result = test_repository_run.start(DB, run)
        elif action in {"status", "verify"}:
            result = test_repository_run.status(DB, run, verify=action == "verify")
        else:
            raise ValueError("Unknown repository test action.")
        self.send_json(200, result)

    def do_POST(self) -> None:
        path = urlparse(self.path).path
        if not self.local_host():
            self.send_json(403, {"error": "local requests only"})
            return
        if path.startswith("/api/v2/"):
            self.handle_v2(path)
            return
        length = int(self.headers.get("Content-Length", "0"))
        if length > (25 * 1024 * 1024 if path == "/api/data/import" else 300 * 1024):
            self.send_json(413, {"error": "request too large"})
            return
        try:
            raw = self.rfile.read(length)
            payload = json.loads(raw) if raw else {}
            if path in ("/api/workflows/blocker-decision", "/api/workflows/control", "/api/workflows/a0-plan", "/api/workflows/a0-review", "/api/workflows/a0-closeout"):
                origin = self.headers.get("Origin", "")
                if origin != f"http://{self.headers.get('Host')}" or self.headers.get("Sec-Fetch-Site", "same-origin") != "same-origin" or self.headers.get("Content-Type", "").split(";")[0].strip().lower() != "application/json":
                    self.send_json(403, {"error": "Decide from this local dashboard"})
                    return
                try:
                    result = (orchestrator.dashboard_blocker_decision(DB, payload) if path.endswith("blocker-decision") else
                              orchestrator.dashboard_queue_a0_plan(DB, payload) if path.endswith("a0-plan") else
                              orchestrator.dashboard_queue_a0_review(DB, payload) if path.endswith("a0-review") else
                              orchestrator.dashboard_queue_a0_closeout(DB, payload) if path.endswith("a0-closeout") else
                              orchestrator.dashboard_workflow_control(DB, payload))
                    self.send_json(200, result)
                except orchestrator.Rejected as error:
                    self.send_json(error.status, {"error": error.error.get("message", "Decision rejected")})
                return
            if path == "/api/workflow-test/start":
                origin = self.headers.get("Origin", "")
                if origin != f"http://{self.headers.get('Host')}" or self.headers.get("Sec-Fetch-Site", "same-origin") != "same-origin" or self.headers.get("Content-Type", "").split(";")[0].strip().lower() != "application/json":
                    self.send_json(403, {"error": "Start tests from this local dashboard"})
                    return
                try:
                    self.send_json(200, orchestrator.start_dashboard_test(DB, payload))
                except orchestrator.Rejected as error:
                    self.send_json(error.status, {"error": error.error.get("message", "Test start rejected")})
                return
            if path == "/api/extension-registrations/remove":
                if self.headers.get("Origin") or self.headers.get("Sec-Fetch-Site"):
                    self.send_json(403, {"error": "pairing removal requires a local application"})
                    return
                if not isinstance(payload, dict) or "installation_id" not in payload:
                    raise ValueError("installation ID is required")
                installation = payload["installation_id"]
                if installation is not None and (not isinstance(installation, str) or not re.fullmatch(
                    r"[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}", installation
                )):
                    raise ValueError("invalid installation ID")
                paired_at = payload.get("paired_at")
                if not isinstance(paired_at, str) or not paired_at:
                    raise ValueError("pairing timestamp is required")
                with connect() as db:
                    removed = db.execute(
                        "DELETE FROM extension_sessions WHERE installation_id=? AND paired_at=?",
                        (installation or "", paired_at)
                    ).rowcount
                    if removed:
                        db.execute("DELETE FROM extension_registrations WHERE installation_id=?", (installation,))
                if not removed:
                    self.send_json(409, {"error": "pairing changed; refresh the connection list"})
                    return
                self.send_json(200, {"removed": True})
                return
            if path == "/api/workflow/desktop/repository-test":
                if self.headers.get("Origin") or self.headers.get("Sec-Fetch-Site"):
                    self.send_json(403, {"error": "Desktop repository tests require a local application"})
                    return
                self.repository_test(payload)
                return
            if path == "/api/workflow/desktop/chats":
                if self.headers.get("Origin") or self.headers.get("Sec-Fetch-Site"):
                    self.send_json(403, {"error": "Desktop workflow requires a local application"})
                    return
                self.send_json(200, workflow.acknowledge_desktop_chat(DB, payload))
                return
            if path == "/api/diagnostics/mcp":
                if self.headers.get("Origin") or self.headers.get("Sec-Fetch-Site"):
                    self.send_json(403, {"error": "desktop diagnostic requests only"})
                    return
                self.send_json(200, check_mcp_plugin())
                return
            if path == "/api/diagnostics/desktop":
                if self.headers.get("Origin") or self.headers.get("Sec-Fetch-Site"):
                    self.send_json(403, {"error": "desktop heartbeat requires a local application"})
                    return
                Handler.desktop_contact = datetime.now(timezone.utc)
                self.send_json(200, {"name": mcp_server.SERVER_NAME})
                return
            if path == "/api/diagnostics/probe":
                if self.headers.get("Origin") or self.headers.get("Sec-Fetch-Site"):
                    self.send_json(403, {"error": "desktop diagnostic requests only"})
                    return
                nonce = payload.get("nonce", "") if isinstance(payload, dict) else ""
                if not isinstance(nonce, str) or not re.fullmatch(r"[a-f0-9]{32}", nonce):
                    raise ValueError("invalid diagnostics nonce")
                now = datetime.now(timezone.utc)
                with connect() as db:
                    paired = db.execute("SELECT 1 FROM extension_sessions LIMIT 1").fetchone()
                    if not paired or not paired[0]:
                        self.send_json(409, {"error": "extension is not paired"})
                        return
                    db.execute("DELETE FROM extension_outbox WHERE kind=? AND (name=? OR created_at<?)",
                        ("connection-check", nonce, (now - timedelta(minutes=2)).isoformat()))
                    db.execute("INSERT INTO extension_outbox(kind,name,payload_json,created_at) VALUES (?,?,?,?)",
                        ("connection-check", nonce, json.dumps({"message": "AgentSync Desktop connection check"}), now.isoformat()))
                self.send_json(200, {"queued": True})
                return
            if path == "/api/bridge/pairing-code":
                origin = self.headers.get("Origin", "")
                if origin and origin not in ("http://127.0.0.1:8765", "http://localhost:8765"):
                    self.send_json(403, {"error": "pairing code can only be rotated from the local dashboard"})
                    return
                code = mcp_server.rotate_extension_pairing_code()
                self.send_json(200, {"code": code})
                return
            if path == "/api/data/reset-all":
                origin = self.headers.get("Origin", "")
                fetch_site = self.headers.get("Sec-Fetch-Site", "")
                local_origins = {f"http://127.0.0.1:{PORT}", f"http://localhost:{PORT}"}
                if (origin and origin not in local_origins) or (fetch_site and fetch_site not in ("same-origin", "same-site")):
                    self.send_json(403, {"error": "Reset requires the local AgentSync dashboard or Desktop app"})
                    return
                generation = os.urandom(16).hex()
                with connect() as db:
                    db.execute("BEGIN IMMEDIATE")
                    tables = {r[0] for r in db.execute("SELECT name FROM sqlite_master WHERE type='table'")}
                    # Keep schema and connection identities so a fresh workflow can
                    # start without re-enrolling Desktop or re-pairing Chrome.
                    retained = {"v2_schema", "v2_clients", "v2_paired_extensions",
                                "server_state", "extension_auth", "extension_sessions",
                                "extension_registrations"}
                    for table in sorted(tables):
                        if table not in retained and table != "sqlite_sequence":
                            db.execute(f'DELETE FROM "{table}"')
                    if "sqlite_sequence" in tables:
                        db.execute("DELETE FROM sqlite_sequence")
                    db.execute("CREATE TABLE IF NOT EXISTS data_reset_generation (id INTEGER PRIMARY KEY CHECK(id=1),generation TEXT NOT NULL)")
                    db.execute("INSERT OR REPLACE INTO data_reset_generation VALUES(1,?)", (generation,))
                    db.commit()
                backup_current_database()
                self.send_json(200, {"cleared": True, "scope": "all-agent-sync-state", "generation": generation})
                return
            if path == "/api/data/clear":
                origin = self.headers.get("Origin", "")
                if origin and origin not in ("http://127.0.0.1:8765", "http://localhost:8765"):
                    self.send_json(403, {"error": "data can only be cleared from the local dashboard"})
                    return
                with connect() as db:
                    for table in ("event_queue", "subscriptions", "messages", "activity", "extension_inbox", "extension_outbox"):
                        db.execute(f"DELETE FROM {table}")
                    db.commit()
                mcp_server.record_activity("data_cleared", "Local messages, events, extension history, and activity were cleared")
                backup_current_database()
                self.send_json(200, {"cleared": True})
                return
            if path == "/api/data/import":
                origin = self.headers.get("Origin", "")
                if origin and origin not in ("http://127.0.0.1:8765", "http://localhost:8765"):
                    self.send_json(403, {"error": "data can only be imported from the local dashboard"})
                    return
                import_payload(payload)
                backup_current_database()
                self.send_json(200, {"imported": True})
                return
            if path == "/api/server/stop":
                origin = self.headers.get("Origin", "")
                if origin and origin not in ("http://127.0.0.1:8765", "http://localhost:8765"):
                    self.send_json(403, {"error": "the dashboard can only be stopped from this computer"})
                    return
                self.send_json(200, {"stopping": True, "message": "Server stopping. Restart it from AgentSync Desktop."})
                threading.Thread(target=self.server.shutdown, name="dashboard-shutdown", daemon=True).start()
                return
            if path.startswith("/api/extension/"):
                origin = self.headers.get("Origin", "")
                if not self.is_extension_origin(origin):
                    self.send_json(403, {"error": "Chrome extension origin required"})
                    return
                if path == "/api/extension/pair":
                    code = payload.get("code") if isinstance(payload, dict) else None
                    token = mcp_server.pair_extension(code, mcp_server.extension_registration(origin, payload))
                    if not token:
                        self.send_json(403, {"error": "pairing code is invalid or already used"})
                        return
                    self.send_json(200, {"token": token})
                    return
                token = self.extension_token()
                heartbeat = path == "/api/extension/heartbeat"
                registration = mcp_server.extension_registration(origin, payload) if heartbeat else None
                if not token or not mcp_server.authorize_extension(token, heartbeat=heartbeat, registration=registration):
                    self.send_json(401, {"error": "extension is not paired"})
                    return
                if path == "/api/extension/workflow/repository-test":
                    self.repository_test(payload)
                    return
                if path == "/api/extension/workflow/batches":
                    self.send_json(200, workflow.import_batch(DB, payload))
                    return
                if heartbeat:
                    with connect() as db:
                        checks = db.execute(
                            "SELECT id FROM extension_outbox WHERE acknowledged=0 AND kind='connection-check' "
                            "AND julianday(created_at)>julianday('now','-2 minutes') ORDER BY id LIMIT 100"
                        ).fetchall()
                    self.send_json(200, {"received": True, "diagnostic_ids": [row[0] for row in checks]})
                    return
                if path == "/api/extension/items":
                    kind = payload.get("kind") if isinstance(payload, dict) else None
                    name = payload.get("name") if isinstance(payload, dict) else None
                    item = payload.get("payload") if isinstance(payload, dict) else None
                    if kind not in ("message", "data", "event") or "payload" not in payload:
                        raise ValueError("kind must be message, data, or event, with a payload")
                    if kind == "message" and (not isinstance(item, str) or not item.strip()):
                        raise ValueError("message payload must be a non-empty string")
                    if kind == "event" and (not isinstance(name, str) or not name.strip() or len(name) > 120):
                        raise ValueError("event items require a name of 1 to 120 characters")
                    encoded = json.dumps(item, ensure_ascii=False, separators=(",", ":"))
                    if len(encoded.encode("utf-8")) > 256 * 1024:
                        raise ValueError("payload exceeds 256 KiB")
                    created_at = datetime.now(timezone.utc).isoformat()
                    with connect() as db:
                        cursor = db.execute("INSERT INTO extension_inbox(kind,name,payload_json,created_at) VALUES(?,?,?,?)", (kind, name.strip() if isinstance(name, str) else None, encoded, created_at))
                        item_id = int(cursor.lastrowid)
                        db.commit()
                    mcp_server.record_activity("extension_incoming_" + kind, name or (item if isinstance(item, str) else encoded))
                    self.send_json(200, {"received": True, "id": item_id, "created_at": created_at})
                    return
                if path == "/api/extension/ack":
                    ids = payload.get("ids") if isinstance(payload, dict) else None
                    if not isinstance(ids, list) or len(ids) > 100 or any(not isinstance(item_id, int) or item_id < 1 for item_id in ids):
                        raise ValueError("ids must be a list of up to 100 positive integers")
                    if ids:
                        placeholders = ",".join("?" for _ in ids)
                        with connect() as db:
                            db.execute("BEGIN IMMEDIATE")
                            active = db.execute("SELECT 1 FROM extension_sessions WHERE token_hash=?",
                                (hashlib.sha256(token.encode()).hexdigest(),)).fetchone()
                            if not active:
                                self.send_json(401, {"error": "extension is not paired"})
                                return
                            replied = db.execute(
                                f"SELECT 1 FROM extension_outbox WHERE id IN ({placeholders}) AND kind='connection-check' AND acknowledged=0 LIMIT 1",
                                ids).fetchone()
                            if replied:
                                db.execute("""UPDATE extension_registrations SET diagnostic_at=?
                                    WHERE installation_id=(SELECT installation_id FROM extension_sessions WHERE token_hash=?)""",
                                    (datetime.now(timezone.utc).isoformat(), hashlib.sha256(token.encode()).hexdigest()))
                            db.execute(f"UPDATE extension_outbox SET acknowledged=1 WHERE id IN ({placeholders})", ids)
                            db.commit()
                    self.send_json(200, {"acknowledged": len(ids)})
                    return
                self.send_json(404, {"error": "not found"})
                return
            if path != "/api/trigger":
                self.send_json(404, {"error": "not found"})
                return
            origin = self.headers.get("Origin", "")
            if origin and origin not in ("http://127.0.0.1:8765", "http://localhost:8765"):
                self.send_json(403, {"error": "event trigger is available from the local dashboard only"})
                return
            message = payload.get("message", "") if isinstance(payload, dict) else ""
            if not isinstance(message, str) or not message.strip() or len(message) > 4000:
                raise ValueError("Enter a message between 1 and 4000 characters")
            event_id = mcp_server.enqueue_event(message.strip())
            self.send_json(200, {"queued": True, "event_id": event_id})
        except (json.JSONDecodeError, ValueError, sqlite3.Error, OSError) as exc:
            self.send_json(400, {"error": str(exc)})


def watch_desktop(stop: threading.Event, executable: Path) -> None:
    while not stop.is_set():
        delay = 10
        try:
            running = subprocess.run(
                ["tasklist.exe", "/FI", f"IMAGENAME eq {executable.name}", "/FO", "CSV", "/NH"],
                capture_output=True, text=True, errors="replace", timeout=5, check=True,
                creationflags=subprocess.CREATE_NO_WINDOW,
            )
            if not any(line.casefold().startswith(f'"{executable.name.casefold()}",')
                       for line in running.stdout.splitlines()):
                with orchestrator.transaction(DB) as db:
                    clients = db.execute("""SELECT DISTINCT d.* FROM v2_clients d
                        JOIN v2_commands c ON c.client_id=d.id
                        WHERE d.kind='DESKTOP' AND d.revoked=0 AND c.acked=0""").fetchall()
                    needed = any(
                        command["kind"] != "USER_DECISION_REQUIRED"
                        and (command["dispatchAllowed"] or command["reclaimable"])
                        for client in clients
                        for command in orchestrator.run(db, client, "commands", {})["commands"]
                    )
                if needed and not stop.is_set():
                    delay = 60
                    subprocess.Popen([str(executable)], cwd=executable.parent)
                    mcp_server.record_activity("desktop_started", "Pending workflow command")
        except (OSError, sqlite3.Error, subprocess.SubprocessError, orchestrator.Rejected) as error:
            mcp_server.record_activity("desktop_start_check_failed", str(error))
            delay = 60
        stop.wait(delay)


def verify_captured_repository_setups(stop: threading.Event) -> None:
    while not stop.is_set():
        try:
            with connect() as db:
                pending = db.execute("""SELECT c.*, p.id AS prompt_id
                    FROM v2_commands c JOIN v2_workflows w ON w.id=c.workflow_id
                    JOIN v2_prompts p ON p.workflow_id=w.id
                        AND p.conversation_id=json_extract(c.body,'$.conversationId')
                        AND p.id<>json_extract(c.body,'$.priorPromptId')
                    WHERE c.kind='COORDINATOR_REPOSITORY_SETUP' AND c.acked=0
                      AND w.state='REPOSITORY_PREFLIGHT' AND p.stage='C_WORK'
                      AND p.state='RESPONSE_CAPTURED'""").fetchall()
            for command in pending:
                if stop.is_set():
                    break
                try:
                    with orchestrator.transaction(DB) as db:
                        client = db.execute("SELECT * FROM v2_clients WHERE id=? AND revoked=0",
                                            (command["client_id"],)).fetchone()
                        if not client or orchestrator.dispatch_paused(db):
                            continue
                        payload = json.loads(command["body"])
                        prompt = db.execute("SELECT fingerprint FROM v2_prompts WHERE id=?",
                                            (command["prompt_id"],)).fetchone()
                        if not prompt or prompt["fingerprint"] != orchestrator.digest(orchestrator.repository_setup_prompt(payload)):
                            continue
                        orchestrator.complete_coordinator_setup(db, client, {
                            "workflowId": command["workflow_id"], "promptId": command["prompt_id"],
                            "idempotencyKey": command["id"] + ":server-verify",
                        })
                        db.execute("UPDATE v2_commands SET acked=1 WHERE id=?", (command["id"],))
                except orchestrator.Rejected as error:
                    print(f"Repository setup verification pending: {error.error['message']}", file=sys.stderr, flush=True)
        except sqlite3.Error as error:
            print(f"Repository setup verification deferred: {error}", file=sys.stderr, flush=True)
        stop.wait(30)


def main() -> None:
    mcp_server.init_db()
    server = ThreadingHTTPServer((HOST, PORT), Handler)
    stop = threading.Event()
    with orchestrator.transaction(DB):
        pass
    threading.Thread(target=verify_captured_repository_setups, args=(stop,), daemon=True).start()
    desktop = Path(__file__).resolve().parent.parent / "AgentSync.Desktop.exe"
    watcher = None
    if os.name == "nt" and desktop.is_file():
        watcher = threading.Thread(target=watch_desktop, args=(stop, desktop), daemon=True)
        watcher.start()
    print(f"AgentSync Desktop MCP: http://{HOST}:{PORT}", flush=True)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("Dashboard stopped.", flush=True)
    finally:
        stop.set()
        server.server_close()


if __name__ == "__main__":
    main()

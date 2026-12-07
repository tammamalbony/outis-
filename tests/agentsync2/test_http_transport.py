"""Exercise the actual dashboard HTTP transport with a disposable local store."""
import json
from contextlib import closing
import os
from pathlib import Path
import socket
import sqlite3
import subprocess
import sys
import tempfile
import time
import unittest
from urllib.error import HTTPError
from urllib.request import Request, urlopen

ROOT = Path(__file__).resolve().parents[2]
SERVER = ROOT / "local-mcp-test-plugin" / "server"
sys.path.insert(0, str(SERVER))
import orchestrator


class HttpTransportTests(unittest.TestCase):
    def test_a0_plan_route_requires_dashboard_origin(self):
        body = json.dumps({"workflowId": "missing", "expectedVersion": 0, "idempotencyKey": "fixture"}).encode()
        for action in ("a0-plan", "a0-review", "a0-closeout"):
            url = f"http://127.0.0.1:{self.port}/api/workflows/{action}"
            for origin, expected in ((None, 403), ("https://example.com", 403), (f"http://127.0.0.1:{self.port}", 404)):
                headers = {"Content-Type": "application/json"}
                if origin:
                    headers["Origin"] = origin
                with self.assertRaises(HTTPError) as error:
                    urlopen(Request(url, data=body, headers=headers, method="POST"))
                self.assertEqual(error.exception.code, expected)

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.db = Path(self.tmp.name) / "LocalMcpTest" / "events.sqlite3"
        self.db.parent.mkdir()
        with socket.socket() as sock:
            sock.bind(("127.0.0.1", 0))
            self.port = sock.getsockname()[1]
        self.process = None
        self.addCleanup(self.stop_server)
        self.start_server()

    def start_server(self):
        env = {**os.environ, "LOCALAPPDATA": self.tmp.name,
               "LOCAL_MCP_DASHBOARD_PORT": str(self.port)}
        self.process = subprocess.Popen([sys.executable, str(SERVER / "dashboard.py")],
                                        cwd=SERVER, env=env, stdout=subprocess.DEVNULL,
                                        stderr=subprocess.DEVNULL)
        deadline = time.monotonic() + 15
        while time.monotonic() < deadline:
            if self.process.poll() is not None:
                self.fail("Disposable dashboard exited during startup")
            try:
                with socket.create_connection(("127.0.0.1", self.port), timeout=0.2):
                    return
            except OSError:
                time.sleep(0.05)
        self.fail("Disposable dashboard did not start")

    def stop_server(self):
        if self.process is not None and self.process.poll() is None:
            self.process.terminate()
            self.process.wait(timeout=10)
        self.process = None

    def call(self, op, body, token=None):
        headers = {"Content-Type": "application/json"}
        if token:
            headers["Authorization"] = "Bearer " + token
        request = Request(f"http://127.0.0.1:{self.port}/api/v2/{op}",
                          data=json.dumps(body).encode(), headers=headers, method="POST")
        try:
            with urlopen(request, timeout=5) as response:
                return response.status, json.load(response)
        except HTTPError as error:
            return error.code, json.load(error)

    def dashboard_start(self, body, origin):
        headers = {"Content-Type": "application/json"}
        if origin is not None:
            headers["Origin"] = origin
        request = Request(f"http://127.0.0.1:{self.port}/api/workflow-test/start",
                          data=json.dumps(body).encode(), headers=headers, method="POST")
        try:
            with urlopen(request, timeout=5) as response:
                return response.status, json.load(response)
        except HTTPError as error:
            return error.code, json.load(error)

    def dashboard_decide(self, body, origin):
        headers = {"Content-Type": "application/json"}
        if origin is not None:
            headers["Origin"] = origin
        request = Request(f"http://127.0.0.1:{self.port}/api/workflows/blocker-decision",
                          data=json.dumps(body).encode(), headers=headers, method="POST")
        try:
            with urlopen(request, timeout=5) as response:
                return response.status, json.load(response)
        except HTTPError as error:
            return error.code, json.load(error)

    def register(self, kind, installation):
        code = orchestrator.issue_enrollment(self.db, kind)
        status, result = self.call("register", {"kind": kind, "installationId": installation, "code": code})
        self.assertEqual(status, 200)
        return result["token"]

    def test_http_auth_replay_isolation_and_restart(self):
        desktop = self.register("DESKTOP", "test-desktop")
        first = self.register("EXTENSION", "test-extension-1")
        second = self.register("EXTENSION", "test-extension-2")
        payload = {"idempotencyKey": "http-upload", "todo": {"name": "TODO.md", "content": "Synthetic task"},
                   "repository": "example/disposable", "baseBranch": "main", "instructions": "Synthetic",
                   "policy": {"merge": "NEVER", "cleanup": "RETAIN"}}
        status, created = self.call("upload", payload, first)
        self.assertEqual(status, 200)
        self.assertEqual(self.call("upload", payload, first), (status, created))
        self.assertEqual(self.call("status", {"workflowId": created["workflowId"]}, second)[0], 403)
        self.assertEqual(self.call("heartbeat", {}, "invalid-token")[0], 401)
        self.stop_server()
        self.start_server()
        self.assertEqual(self.call("upload", payload, first), (status, created))
        self.assertEqual(self.call("status", {"workflowId": created["workflowId"]}, desktop)[0], 200)
        commands = self.call("commands", {}, desktop)[1]["commands"]
        planning = next(command for command in commands if command["workflowId"] == created["workflowId"] and command["kind"] == "PREPARE_TASK_LIST")
        request = {"workflowId": created["workflowId"], "commandId": planning["commandId"]}
        status, result = self.call("planning_prompt", request, desktop)
        self.assertEqual(status, 200)
        self.assertIn("Synthetic task", result["prompt"])
        self.assertEqual(self.call("planning_prompt", request, second)[0], 403)

    def test_detector_reports_are_authenticated_validated_and_visible(self):
        desktop = self.register("DESKTOP", "detector-desktop")
        chrome = self.register("EXTENSION", "detector-chrome")
        state = {"activity": "IDLE", "composer": "EMPTY", "prompt": "UNKNOWN",
                 "detectors": {"voice": True, "arrow": False, "stop": False}}
        self.assertEqual(self.call("detector_status", state)[0], 401)
        self.assertEqual(self.call("detector_status", {**state, "detectors": {"voice": "yes", "arrow": False, "stop": False}}, desktop)[0], 400)
        self.assertEqual(self.call("detector_status", state, desktop)[0], 200)
        self.assertEqual(self.call("detector_status", {**state, "activity": "WORKING"}, chrome)[0], 200)
        with urlopen(f"http://127.0.0.1:{self.port}/api/workflow-test/detectors") as response:
            reports = json.load(response)["detectors"]
        self.assertEqual({row["kind"] for row in reports}, {"DESKTOP", "EXTENSION"})
        self.assertEqual(next(row for row in reports if row["kind"] == "DESKTOP")["state"], state)

    def test_dashboard_records_blocker_choice_once(self):
        desktop = self.register("DESKTOP", "decision-desktop")
        extension = self.register("EXTENSION", "decision-extension")
        status, created = self.call("upload", {"idempotencyKey": "decision-upload", "todo": {"name": "TODO.md", "content": "fixture"},
            "repository": "example/decision", "baseBranch": "main", "instructions": "", "policy": {}}, extension)
        self.assertEqual(status, 200)
        wid = created["workflowId"]
        blocker = {"question": "Choose approach", "why": "Need a decision", "options": [
            {"optionId": "one", "label": "One", "consequence": "First"}, {"optionId": "two", "label": "Two", "consequence": "Second"}],
            "recommendedOptionId": "one", "blockedScope": ["planning"], "partialWork": "MUST_PAUSE"}
        with orchestrator.transaction(self.db) as db:
            workflow = db.execute("SELECT * FROM v2_workflows WHERE id=?", (wid,)).fetchone()
            agent = db.execute("SELECT * FROM v2_agents WHERE workflow_id=? AND slot='PLANNING'", (wid,)).fetchone()
            chat = db.execute("SELECT * FROM v2_conversations WHERE agent_id=?", (agent["id"],)).fetchone()
            db.execute("UPDATE v2_workflows SET state='WAITING_FOR_USER',resume_state='PREPARING_TASK_LIST' WHERE id=?", (wid,))
            db.execute("INSERT INTO v2_blockers VALUES(?,?,?,NULL)", ("fixture-blocker", wid, orchestrator.encoded(blocker)))
            db.execute("INSERT INTO v2_blocker_context VALUES(?,?,?,?,?,?,?,?,?,0)", ("fixture-blocker", "PLANNING", agent["id"], chat["id"], chat["epoch"], None, None, None, workflow["desktop"]))
            command = orchestrator.enqueue(db, workflow["desktop"], wid, "USER_DECISION_REQUIRED", {"blockerMessageId": "fixture-blocker"})
            version = workflow["version"]
        with urlopen(f"http://127.0.0.1:{self.port}/api/local-workflows") as response:
            visible = next(w for w in json.load(response)["workflows"] if w["workflowId"] == wid)
        self.assertEqual(visible["pendingBlocker"]["question"], "Choose approach")
        request = {"workflowId": wid, "blockerMessageId": "fixture-blocker", "selectedOptionId": "one", "expectedVersion": version, "idempotencyKey": "decision-request"}
        origin = f"http://127.0.0.1:{self.port}"
        self.assertEqual(self.dashboard_decide(request, None)[0], 403)
        self.assertEqual(self.dashboard_decide(request, "https://example.com")[0], 403)
        self.assertEqual(self.dashboard_decide({**request, "expectedVersion": version + 1}, origin)[0], 409)
        self.assertEqual(self.dashboard_decide({**request, "selectedOptionId": "missing"}, origin)[0], 409)
        accepted = self.dashboard_decide(request, origin)
        self.assertEqual(accepted[0], 200)
        self.assertEqual(self.dashboard_decide(request, origin), accepted)
        self.assertTrue(self.dashboard_decide({**request, "idempotencyKey": "retry"}, origin)[1]["alreadyRecorded"])
        self.assertEqual(self.dashboard_decide({**request, "selectedOptionId": "two", "idempotencyKey": "other"}, origin)[0], 409)
        self.assertEqual(self.call("status", {"workflowId": wid}, desktop)[1]["state"], "PREPARING_TASK_LIST")
        with closing(sqlite3.connect(self.db)) as db:
            self.assertEqual(db.execute("SELECT acked FROM v2_commands WHERE id=?", (command,)).fetchone()[0], 1)

    def test_desktop_starts_server_test_once_for_a_paired_profile(self):
        desktop = self.register("DESKTOP", "desktop-server-test")
        token, extension_id, installation = "fixture-pairing", "a" * 32, "profile-server-test"
        timestamp = orchestrator.now()
        with closing(sqlite3.connect(self.db)) as db:
            db.execute("INSERT INTO extension_sessions(installation_id,token_hash,paired_at,last_seen) VALUES (?,?,?,?)",
                       (installation, orchestrator.digest(token), timestamp, timestamp))
            db.execute("INSERT INTO extension_registrations(installation_id,extension_id,version,paired_at,last_seen) VALUES (?,?,?,?,?)",
                       (installation, extension_id, "fixture", timestamp, timestamp))
            db.commit()
        paired = orchestrator.register_paired_extension(self.db, {"installationId": "v2-fixture"}, token, extension_id)
        body = {"idempotencyKey": "server-test-http", "installationId": installation,
                "todo": {"name": "test.md", "content": "fixture task"}, "repository": "example/disposable",
                "baseBranch": "main", "chromeProfile": "Fixture"}
        self.assertEqual(self.call("start_server_test", body, paired["token"])[0], 403)
        status, created = self.call("start_server_test", body, desktop)
        self.assertEqual(status, 200)
        self.assertEqual(self.call("start_server_test", body, desktop), (status, created))
        self.stop_server()
        self.start_server()
        self.assertEqual(self.call("start_server_test", body, desktop), (status, created))
        self.assertEqual(self.call("status", {"workflowId": created["workflowId"]}, paired["token"])[0], 200)
        with closing(sqlite3.connect(self.db)) as db:
            desktop_id = db.execute("SELECT id FROM v2_clients WHERE kind='DESKTOP' AND installation=?", ("desktop-server-test",)).fetchone()[0]
        request = {**body, "idempotencyKey": "dashboard-http", "desktopClientId": desktop_id, "repository": "example/other"}
        self.assertEqual(self.dashboard_start(request, None)[0], 403)
        self.assertEqual(self.dashboard_start(request, "https://example.com")[0], 403)
        origin = f"http://127.0.0.1:{self.port}"
        status, created = self.dashboard_start(request, origin)
        self.assertEqual(status, 200)
        self.assertEqual(self.dashboard_start(request, origin), (status, created))
        self.assertEqual(self.dashboard_start({**request, "repository": "example/changed"}, origin)[0], 409)
        self.stop_server()
        self.start_server()
        self.assertEqual(self.dashboard_start(request, origin), (status, created))


if __name__ == "__main__":
    unittest.main()

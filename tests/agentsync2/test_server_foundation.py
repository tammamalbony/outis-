"""Direct production dispatcher integration tests for Agent 1's mapped foundation.

No HTTP/MCP transport or real provider UI is used. Run only against a pinned,
ready server branch plus this QA branch in a disposable checkout. Missing
orchestrator is a hard error, not a skip/pass. Future gates remain in test plan.
"""
import copy
from contextlib import closing
import hashlib
import json
from pathlib import Path
import sqlite3
import sys
import tempfile
import unittest
import uuid

from legacy_fixture import seed, snapshot
from test_protocol_schema import NOW, task

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "local-mcp-test-plugin" / "server"))
import orchestrator as api


class ServerFoundationTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.path = Path(self.tmp.name) / "test.sqlite3"
        self.d = self.register("DESKTOP", "desktop-1")
        self.e1 = self.register("EXTENSION", "extension-1")
        self.e2 = self.register("EXTENSION", "extension-2")

    def register(self, kind, installation):
        code = api.issue_enrollment(self.path, kind)
        body = dict(kind=kind, installationId=installation, code=code)
        return api.dispatch(self.path, "register", body)

    def call(self, client, op, body=None):
        return api.dispatch(self.path, op, body or {}, client["token"])

    def rejected(self, client, op, body, code):
        with self.assertRaises(api.Rejected) as ctx:
            self.call(client, op, body)
        self.assertEqual(ctx.exception.error["code"], code)

    def upload_body(self, repo="example/qa-one", key="upload-one"):
        return dict(idempotencyKey=key, todo=dict(name="TODO.md", content="First\nSecond\n"),
                    repository=repo, baseBranch="main", instructions="Synthetic only",
                    policy=dict(merge="NEVER", cleanup="RETAIN"))

    def upload(self, client=None, repo="example/qa-one", key="upload-one"):
        return self.call(client or self.e1, "upload", self.upload_body(repo, key))

    def state(self, client, workflow):
        return self.call(client, "status", {"workflowId": workflow["workflowId"]})

    def reserve_message(self, workflow, key):
        return self.call(self.d, "reserve", dict(workflowId=workflow["workflowId"],
                         kind="MESSAGE", idempotencyKey=key,
                         expectedVersion=self.state(self.d, workflow)["version"]))["id"]

    def packet(self, workflow, kind, payload, key, correlation=None):
        mid = self.reserve_message(workflow, "reserve-" + key)
        version = self.state(self.d, workflow)["version"]
        message = dict(
            schemaVersion="2.0", messageId=mid, type=kind, workflowId=workflow["workflowId"],
            actor=dict(kind="DESKTOP", clientId=self.d["clientId"]), sentAt=NOW,
            idempotencyKey=key, payload=payload)
        if correlation is not None:
            message["correlation"] = correlation
        return dict(idempotencyKey=key, expectedVersion=version, message=message)

    def mutate(self, client, workflow, operation, **fields):
        status = self.state(client, workflow)
        return self.call(client, operation, dict(workflowId=workflow["workflowId"],
                    idempotencyKey="qa-" + str(uuid.uuid4()), expectedVersion=status["version"], **fields))

    def capture_planning_stage(self, workflow, correlation, stage):
        prompt = self.mutate(self.d, workflow, "record", kind="PROMPT", content="QA prompt " + stage,
                             stage=stage, correlation=correlation)
        prompt_correlation = {**correlation, "promptId": prompt["ref"]}
        submission = dict(promptId=prompt["ref"], agentId=correlation["agentId"],
                          conversationId=correlation["conversationId"], stage=stage,
                          promptFingerprint=prompt["fingerprint"], submissionState="INTENDED")
        self.call(self.d, "message", self.packet(workflow, "PROMPT_SUBMISSION", submission,
                  "intent-" + stage, prompt_correlation))
        submission["submissionState"] = "CONFIRMED"
        self.call(self.d, "message", self.packet(workflow, "PROMPT_SUBMISSION", submission,
                  "confirmed-" + stage, prompt_correlation))
        response = self.mutate(self.d, workflow, "record", kind="RESPONSE", content="QA response " + stage,
                               correlation=prompt_correlation)
        captured = dict(promptId=prompt["ref"], agentId=correlation["agentId"],
                        conversationId=correlation["conversationId"], responseRef=response["ref"],
                        responseFingerprint=response["fingerprint"], complete=True, capturedAt=NOW)
        self.call(self.d, "message", self.packet(workflow, "AGENT_RESPONSE", captured,
                  "response-" + stage, prompt_correlation))
        return prompt_correlation

    def ready_planning(self, workflow):
        agent = self.state(self.d, workflow)["agents"][0]
        correlation = {key: agent[key] for key in ("agentId", "conversationId", "ownershipEpoch")}
        evidence = self.mutate(self.d, workflow, "record", kind="EVIDENCE", content="Verified synthetic planning chat")
        self.mutate(self.d, workflow, "conversation", **correlation,
                    verifiedProviderReference="fixture:" + workflow["workflowId"], evidenceRef=evidence["ref"])
        prompt_correlation = self.capture_planning_stage(workflow, correlation, "A_INITIALIZE")
        self.call(self.d, "message", self.packet(workflow, "INITIALIZATION_ACK",
                  dict(agentId=correlation["agentId"], conversationId=correlation["conversationId"],
                       acknowledgedIdentity=True, waitConfirmed=True), "ack-A", prompt_correlation))
        prompt_correlation = self.capture_planning_stage(workflow, correlation, "B_INSTRUCTIONS")
        self.call(self.d, "message", self.packet(workflow, "INSTRUCTIONS_ACK",
                  dict(agentId=correlation["agentId"], conversationId=correlation["conversationId"],
                       instructionVersion="qa-v1", ready=True), "ack-B", prompt_correlation))
        return self.capture_planning_stage(workflow, correlation, "C_WORK")

    def rows(self, sql, params=()):
        uri = self.path.resolve().as_uri() + "?mode=ro"
        with closing(sqlite3.connect(uri, uri=True)) as db:
            return db.execute(sql, params).fetchall()

    def test_independent_credentials_revoke_and_legacy_token_denied(self):
        self.assertNotEqual(self.e1["clientId"], self.e2["clientId"])
        self.assertNotEqual(self.e1["token"], self.e2["token"])
        self.assertEqual(self.call(self.e1, "heartbeat")["clientId"], self.e1["clientId"])
        self.assertEqual(self.call(self.e2, "heartbeat")["clientId"], self.e2["clientId"])
        api.revoke_client(self.path, self.e1["clientId"])
        self.rejected(self.e1, "heartbeat", {}, "UNAUTHENTICATED")
        self.assertEqual(self.call(self.e2, "heartbeat")["clientId"], self.e2["clientId"])
        with self.assertRaises(api.Rejected):
            api.dispatch(self.path, "heartbeat", {}, "synthetic-nonproduction-token")

    def test_same_key_retry_conflict_and_cross_client_isolation(self):
        body = self.upload_body()
        first = self.call(self.e1, "upload", body)
        self.assertEqual(first, self.call(self.e1, "upload", copy.deepcopy(body)))
        changed = copy.deepcopy(body)
        changed["todo"]["content"] += "changed"
        self.rejected(self.e1, "upload", changed, "CONFLICT")
        other = self.upload(self.e2, "example/qa-two", body["idempotencyKey"])
        self.assertNotEqual(first["workflowId"], other["workflowId"])
        self.rejected(self.e2, "status", {"workflowId": first["workflowId"]}, "FORBIDDEN")
        self.rejected(self.e1, "status", {"workflowId": other["workflowId"]}, "FORBIDDEN")
        self.assertEqual([x["workflowId"] for x in self.call(self.e1, "workflows")["workflows"]],
                         [first["workflowId"]])
        self.assertEqual(len(self.rows("SELECT id FROM v2_inputs")), 2)
        self.assertEqual(len(self.rows("SELECT id FROM v2_events WHERE kind='TODO_UPLOADED'")), 2)

    def test_foreign_desktop_cannot_observe_or_ack_owned_commands(self):
        workflow = self.upload()
        outsider = self.register('DESKTOP', 'desktop-2')
        command = self.call(self.d, 'commands')['commands'][0]
        self.assertEqual(self.call(outsider, 'commands')['commands'], [])
        self.rejected(outsider, 'status', {'workflowId': workflow['workflowId']}, 'FORBIDDEN')
        self.rejected(outsider, 'ack', dict(commandId=command['commandId'],
                                           idempotencyKey='foreign-ack'), 'FORBIDDEN')
        self.assertEqual(self.call(self.d, 'commands')['commands'], [command])

    def test_lost_ack_and_restart_preserve_owned_queue(self):
        workflow = self.upload()
        commands = self.call(self.d, "commands")["commands"]
        self.assertEqual(len(commands), 1)
        command = commands[0]
        self.assertEqual(command["workflowId"], workflow["workflowId"])
        self.assertEqual(command["payload"]["todo"], self.upload_body()["todo"])
        self.assertEqual(self.call(self.e2, "commands")["commands"], [])
        body = dict(commandId=command["commandId"], idempotencyKey="ack-one")
        self.rejected(self.e2, "ack", body, "FORBIDDEN")
        # Dispatcher opens a fresh DB connection every time. Simulates dropped
        # transport result after commit, not a killed server process.
        self.assertEqual(self.call(self.d, "commands")["commands"], commands)
        ack = self.call(self.d, "ack", body)
        self.assertEqual(ack, self.call(self.d, "ack", body))
        self.assertEqual(self.call(self.d, "commands")["commands"], [])
        self.assertEqual(self.state(self.d, workflow)["state"], "PREPARING_TASK_LIST")

    def test_scoped_pause_replay_and_stale_version(self):
        first = self.upload()
        second = self.upload(self.e2, "example/qa-two", "upload-two")
        before = self.state(self.d, second)
        body = dict(workflowId=first["workflowId"], action="PAUSE",
                    idempotencyKey="pause-one", expectedVersion=first["version"])
        self.rejected(self.e1, "control", body, "FORBIDDEN")
        paused = self.call(self.d, "control", body)
        self.assertEqual(paused["state"], "PAUSED")
        self.assertEqual(paused, self.call(self.d, "control", body))
        self.assertEqual(self.state(self.d, second), before)
        self.assertEqual([c["workflowId"] for c in self.call(self.d, "commands")["commands"]],
                         [second["workflowId"]])
        resume = dict(body, action="RESUME", idempotencyKey="resume-one")
        self.rejected(self.d, "control", resume, "STALE_VERSION")
        resumed = self.call(self.d, "control", dict(resume, expectedVersion=paused["version"]))
        self.assertEqual(resumed["state"], "PREPARING_TASK_LIST")

    def test_planning_transaction_rolls_back_invalid_list_then_accepts_order(self):
        workflow = self.upload()
        correlation = self.ready_planning(workflow)
        payload = dict(originalInputRef=workflow["originalInputRef"],
                       tasks=[task("first"), task("second", ["missing"])])
        invalid = self.packet(workflow, "TASK_LIST_SUBMITTED", payload, "invalid-list", correlation)
        before = self.state(self.d, workflow)
        messages_before = self.rows("SELECT id FROM v2_messages ORDER BY id")
        self.rejected(self.d, "message", invalid, "INVALID")
        self.assertEqual(self.state(self.d, workflow), before)
        self.assertEqual(self.rows("SELECT id FROM v2_tasks"), [])
        self.assertEqual(self.rows("SELECT id FROM v2_messages ORDER BY id"), messages_before)
        payload["tasks"][1]["dependencies"] = ["first"]
        valid = self.packet(workflow, "TASK_LIST_SUBMITTED", payload, "valid-list", correlation)
        result = self.call(self.d, "message", valid)
        self.assertEqual(result["taskCount"], 2)
        self.assertEqual(result, self.call(self.d, "message", valid))
        self.assertEqual(result["state"], "INITIALIZING_A0")
        self.assertEqual(self.rows("SELECT source_key FROM v2_tasks ORDER BY position"),
                         [("first",), ("second",)])
        self.assertEqual(self.rows("SELECT id FROM v2_tasks ORDER BY position"),
                         [(x,) for x in result["taskIds"]])
        self.assertEqual(json.loads(self.rows("SELECT body FROM v2_inputs")[0][0]),
                         self.upload_body()["todo"])
        # Preparing a list must not release an active task before readiness.
        self.assertIsNone(self.call(self.d, "active_task",
                          {"workflowId": workflow["workflowId"]})["task"])

    def test_invalid_actor_and_shape_do_not_advance(self):
        workflow = self.upload()
        payload = dict(originalInputRef=workflow["originalInputRef"], tasks=[task("first")])
        body = self.packet(workflow, "TASK_LIST_SUBMITTED", payload, "forged")
        body["message"]["actor"]["clientId"] = self.e2["clientId"]
        before = self.state(self.d, workflow)
        self.rejected(self.d, "message", body, "FORBIDDEN")
        bad = self.packet(workflow, "TASK_LIST_SUBMITTED", payload, "bad-shape")
        bad["message"]["schemaVersion"] = "1.0"
        self.rejected(self.d, "message", bad, "SCHEMA_INVALID")
        self.assertEqual(self.state(self.d, workflow), before)
        self.assertEqual(self.rows("SELECT id FROM v2_tasks"), [])

    def test_evidence_bytes_persist_before_replay(self):
        workflow = self.upload()
        content = "Synthetic café\n"
        body = dict(workflowId=workflow["workflowId"], kind="EVIDENCE",
                    content=content, idempotencyKey="evidence-1",
                    expectedVersion=workflow["version"])
        receipt = self.call(self.e1, "record", body)
        self.assertEqual(receipt["fingerprint"], hashlib.sha256(content.encode()).hexdigest())
        self.assertEqual(receipt, self.call(self.e1, "record", body))
        self.rejected(self.e2, "record", body, "FORBIDDEN")
        self.assertEqual(self.rows("SELECT body FROM v2_records"), [(content,)])

    def test_additive_migration_preserves_legacy_and_is_repeatable(self):
        path = Path(self.tmp.name) / "legacy.sqlite3"
        seed(path)
        before = snapshot(path)
        for _ in range(2):
            with api.transaction(path) as db:
                self.assertEqual(db.execute("SELECT count(*) FROM v2_workflows").fetchone()[0], 0)
            self.assertEqual(snapshot(path), before)
        with self.assertRaises(api.Rejected):
            api.dispatch(path, "heartbeat", {}, "synthetic-nonproduction-token")


if __name__ == "__main__":
    unittest.main()

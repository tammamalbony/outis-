"""Focused v2 checks; every case uses a disposable SQLite database."""
import os
import sqlite3
import tempfile
import unittest
from unittest.mock import patch
import uuid

import orchestrator as v2


class FoundationTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.path = os.path.join(self.tmp.name, "fixture.sqlite3")
        with sqlite3.connect(self.path) as db:
            db.execute("CREATE TABLE workflow_batches (id TEXT PRIMARY KEY, body TEXT NOT NULL)")
            db.execute("INSERT INTO workflow_batches VALUES ('old','original bytes')")
            db.execute("PRAGMA user_version=42")
        self.desktop = self.enroll("DESKTOP", "desktop")
        self.extension = self.enroll("EXTENSION", "ext-one")
        self.other = self.enroll("EXTENSION", "ext-two")

    def enroll(self, kind, installation):
        grant = v2.issue_enrollment(self.path, kind)
        return v2.dispatch(self.path, "register", {"kind": kind, "installationId": installation, "code": grant})

    def call(self, actor, operation, body):
        return v2.dispatch(self.path, operation, body, actor["token"])

    def key(self):
        return str(uuid.uuid4())

    def upload(self, actor=None, repository="owner/repo", key=None, content="TODO original"):
        body = {"idempotencyKey": key or self.key(), "todo": {"name": "TODO.md", "content": content},
                "repository": repository, "baseBranch": "main", "instructions": "", "policy": {}}
        return self.call(actor or self.extension, "upload", body)

    def status(self, wid, actor=None):
        return self.call(actor or self.desktop, "status", {"workflowId": wid})

    def mutate(self, wid, operation, actor=None, **kwargs):
        actor = actor or self.desktop
        return self.call(actor, operation, {"workflowId": wid, "idempotencyKey": self.key(),
                         "expectedVersion": self.status(wid, actor)["version"], **kwargs})

    def message(self, wid, kind, payload, correlation=None, actor=None, version=None):
        actor = actor or self.desktop
        msgid = self.mutate(wid, "reserve", actor, kind="MESSAGE")["id"]
        key = self.key()
        msg = {"schemaVersion": "2.0", "messageId": msgid, "workflowId": wid, "type": kind,
               "actor": {"kind": "DESKTOP", "clientId": actor["clientId"]}, "sentAt": v2.now(),
               "idempotencyKey": key, "payload": payload}
        if correlation is not None:
            msg["correlation"] = correlation
        body = {"idempotencyKey": key, "expectedVersion": self.status(wid)["version"] if version is None else version,
                "message": msg}
        return self.call(actor, "message", body)

    def planning(self, wid):
        agent = self.status(wid)["agents"][0]
        corr = {k: agent[k] for k in ("agentId", "conversationId", "ownershipEpoch")}
        evidence = self.mutate(wid, "record", kind="EVIDENCE", content="Observed exact fixture chat")
        self.mutate(wid, "conversation", **corr, verifiedProviderReference="fixture:" + wid, evidenceRef=evidence["ref"])
        return corr

    def prepare(self, wid, corr, stage):
        prompt = self.mutate(wid, "record", kind="PROMPT", content="Prompt " + stage, stage=stage, correlation=corr)
        pc = {**corr, "promptId": prompt["ref"]}
        payload = {"promptId": prompt["ref"], "agentId": corr["agentId"], "conversationId": corr["conversationId"],
                   "stage": stage, "promptFingerprint": prompt["fingerprint"], "submissionState": "INTENDED"}
        return pc, payload

    def capture(self, wid, corr, stage):
        pc, payload = self.prepare(wid, corr, stage)
        self.message(wid, "PROMPT_SUBMISSION", payload, pc)
        self.message(wid, "PROMPT_SUBMISSION", {**payload, "submissionState": "CONFIRMED"}, pc)
        response = self.mutate(wid, "record", kind="RESPONSE", content="Captured " + stage, correlation=pc)
        self.message(wid, "AGENT_RESPONSE",
                     {"promptId": pc["promptId"], "agentId": pc["agentId"], "conversationId": pc["conversationId"],
                      "responseRef": response["ref"], "responseFingerprint": response["fingerprint"],
                      "complete": True, "capturedAt": v2.now()}, pc)
        return pc

    def ready_planning(self, wid):
        corr = self.planning(wid)
        pc = self.capture(wid, corr, "A_INITIALIZE")
        self.message(wid, "INITIALIZATION_ACK", {"agentId": corr["agentId"], "conversationId": corr["conversationId"],
                     "acknowledgedIdentity": True, "waitConfirmed": True}, pc)
        pc = self.capture(wid, corr, "B_INSTRUCTIONS")
        self.message(wid, "INSTRUCTIONS_ACK", {"agentId": corr["agentId"], "conversationId": corr["conversationId"],
                     "instructionVersion": "1", "ready": True}, pc)
        return self.capture(wid, corr, "C_WORK")

    def test_migration_and_independent_credentials(self):
        self.assertNotEqual(self.extension["token"], self.other["token"])
        with sqlite3.connect(self.path) as db:
            self.assertEqual(db.execute("SELECT body FROM workflow_batches WHERE id='old'").fetchone()[0], "original bytes")
            self.assertEqual(db.execute("PRAGMA user_version").fetchone()[0], 42)
            self.assertNotIn(self.extension["token"], str(db.execute("SELECT * FROM v2_clients").fetchall()))
        v2.revoke_client(self.path, self.other["clientId"])
        with self.assertRaises(v2.Rejected) as caught:
            self.call(self.other, "heartbeat", {})
        self.assertEqual(caught.exception.status, 401)
        self.assertTrue(self.call(self.extension, "heartbeat", {})["ok"])

    def test_duplicate_upload_restart_and_cross_client(self):
        key = self.key()
        first = self.upload(key=key)
        self.assertEqual(first, self.upload(key=key))
        with self.assertRaises(v2.Rejected) as caught:
            self.upload(key=key, content="changed")
        self.assertEqual(caught.exception.status, 409)
        wid = first["workflowId"]
        with self.assertRaises(v2.Rejected):
            self.status(wid, self.other)
        self.assertEqual(self.call(self.extension, "commands", {})["commands"], [])
        cmds = self.call(self.desktop, "commands", {})["commands"]
        self.assertEqual(len(cmds), 1)
        self.assertEqual(cmds[0]["payload"]["todo"]["content"], "TODO original")
        self.assertEqual(cmds, self.call(self.desktop, "commands", {})["commands"])
        with self.assertRaises(v2.Rejected):
            self.call(self.extension, "ack", {"commandId": cmds[0]["commandId"], "idempotencyKey": self.key()})
        self.call(self.desktop, "ack", {"commandId": cmds[0]["commandId"], "idempotencyKey": self.key()})
        self.assertEqual(self.call(self.desktop, "commands", {})["commands"], [])
        historical = self.call(self.desktop, "commands", {"includeAcknowledged": True})["commands"]
        self.assertTrue(historical[0]["acknowledged"])
        self.assertFalse(historical[0]["dispatchAllowed"])

    def test_pause_is_scoped_and_stale_version_rejected(self):
        one = self.upload()["workflowId"]
        two = self.upload(self.other, "owner/other")["workflowId"]
        old = self.status(one)["version"]
        self.mutate(one, "control", action="PAUSE")
        with self.assertRaises(v2.Rejected) as caught:
            self.call(self.desktop, "control", {"workflowId": one, "action": "RESUME",
                      "idempotencyKey": self.key(), "expectedVersion": old})
        self.assertEqual(caught.exception.error["code"], "STALE_VERSION")
        self.assertEqual([c["workflowId"] for c in self.call(self.desktop, "commands", {})["commands"]], [two])
        self.mutate(one, "control", action="RESUME")
        self.assertEqual(self.status(two)["state"], "PREPARING_TASK_LIST")

    def test_fencing_and_uncertain_prompt_recovery(self):
        wid = self.upload()["workflowId"]
        corr = self.planning(wid)
        pc, p = self.prepare(wid, corr, "A_INITIALIZE")
        self.message(wid, "PROMPT_SUBMISSION", p, pc)
        self.message(wid, "PROMPT_SUBMISSION", {**p, "submissionState": "UNCERTAIN"}, pc)
        with self.assertRaises(v2.Rejected):
            self.prepare(wid, corr, "A_INITIALIZE")
        with sqlite3.connect(self.path) as db:
            db.execute("UPDATE v2_conversations SET expires=0 WHERE id=?", (corr["conversationId"],))
        self.call(self.desktop, "heartbeat", {})
        with self.assertRaises(v2.Rejected) as caught:
            self.mutate(wid, "lease", **corr, action="RENEW")
        self.assertEqual(caught.exception.error["code"], "LEASE_EXPIRED")
        evidence = self.mutate(wid, "record", kind="EVIDENCE", content="Fixture observed previous exact send")
        lease = self.mutate(wid, "lease", **corr, action="RECONCILE", evidenceRef=evidence["ref"])
        self.assertEqual(lease["ownershipEpoch"], 2)
        with self.assertRaises(v2.Rejected) as caught:
            self.message(wid, "PROMPT_SUBMISSION", {**p, "submissionState": "CONFIRMED"}, pc)
        self.assertEqual(caught.exception.error["code"], "STALE_EPOCH")
        pc["ownershipEpoch"] = 2
        result = self.message(wid, "RECOVERY_REPORT", {"scope": "PROMPT", "action": "SUBMISSION_CONFIRMED",
                              "outcome": "RECONCILED", "evidenceRefs": [evidence["ref"]], "retryAllowed": False}, pc)
        self.assertEqual(result["promptState"], "SUBMITTED")
        self.assertFalse(result["retryAllowed"])

    def test_planning_task_validation_and_fail_closed_execution(self):
        uploaded = self.upload()
        wid = uploaded["workflowId"]
        pc = self.ready_planning(wid)
        task = {"sourceTaskKey": "first", "title": "First", "description": "First task",
                "dependencies": [], "acceptanceCriteria": ["check"], "deliverables": ["file"],
                "requiredCapabilities": []}
        second = {**task, "sourceTaskKey": "second", "dependencies": ["first"]}
        payload = {"originalInputRef": uploaded["originalInputRef"], "tasks": [task, second]}
        with self.assertRaises(v2.Rejected):
            self.message(wid, "TASK_LIST_SUBMITTED", {**payload, "tasks": [second, task]}, pc)
        with self.assertRaises(v2.Rejected):
            self.message(wid, "TASK_LIST_SUBMITTED", {**payload, "extra": "invalid"}, pc)
        self.assertEqual(self.status(wid)["taskCount"], 0)
        result = self.message(wid, "TASK_LIST_SUBMITTED", payload, pc)
        self.assertEqual(result["taskCount"], 2)
        self.assertEqual(result["state"], "INITIALIZING_A0")
        self.assertEqual(self.status(wid)["cursor"], 0)
        self.assertIsNone(self.call(self.desktop, "active_task", {"workflowId": wid})["task"])
        with self.assertRaises(v2.Rejected) as caught:
            self.message(wid, "TASK_COMPLETE", {"taskId": result["taskIds"][0],
                         "acceptanceResults": [{"criterion": "check", "passed": True, "evidenceRef": "fake"}],
                         "finishAckMessageIds": ["fake"], "evidenceRefs": ["fake"]})
        self.assertEqual(caught.exception.error["code"], "NOT_IMPLEMENTED")
        self.assertEqual(self.status(wid)["cursor"], 0)


if __name__ == "__main__":
    unittest.main()

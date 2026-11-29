"""Focused v2 checks; every case uses a disposable SQLite database."""
import os
import sqlite3
import tempfile
import unittest
from contextlib import closing
from unittest.mock import patch
import uuid

import orchestrator as v2


class FoundationTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.path = os.path.join(self.tmp.name, "fixture.sqlite3")
        with closing(sqlite3.connect(self.path)) as db:
            db.execute("CREATE TABLE workflow_batches (id TEXT PRIMARY KEY, body TEXT NOT NULL)")
            db.execute("INSERT INTO workflow_batches VALUES ('old','original bytes')")
            db.execute("PRAGMA user_version=42")
            db.commit()
        self.desktop = self.enroll("DESKTOP", "desktop")
        self.extension = self.enroll("EXTENSION", "ext-one")
        self.other = self.enroll("EXTENSION", "ext-two")

    def enroll(self, kind, installation):
        grant = v2.issue_enrollment(self.path, kind)
        return {**v2.dispatch(self.path, "register", {"kind": kind, "installationId": installation, "code": grant}), "kind": kind}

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
               "actor": {"kind": actor["kind"], "clientId": actor["clientId"]}, "sentAt": v2.now(),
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

    def prepare(self, wid, corr, stage, actor=None):
        prompt = self.mutate(wid, "record", actor, kind="PROMPT", content="Prompt " + stage, stage=stage, correlation=corr)
        pc = {**corr, "promptId": prompt["ref"]}
        payload = {"promptId": prompt["ref"], "agentId": corr["agentId"], "conversationId": corr["conversationId"],
                   "stage": stage, "promptFingerprint": prompt["fingerprint"], "submissionState": "INTENDED"}
        return pc, payload

    def capture(self, wid, corr, stage, actor=None):
        pc, payload = self.prepare(wid, corr, stage, actor)
        self.message(wid, "PROMPT_SUBMISSION", payload, pc, actor)
        self.message(wid, "PROMPT_SUBMISSION", {**payload, "submissionState": "CONFIRMED"}, pc, actor)
        response = self.mutate(wid, "record", actor, kind="RESPONSE", content="Captured " + stage, correlation=pc)
        self.message(wid, "AGENT_RESPONSE",
                     {"promptId": pc["promptId"], "agentId": pc["agentId"], "conversationId": pc["conversationId"],
                      "responseRef": response["ref"], "responseFingerprint": response["fingerprint"],
                      "complete": True, "capturedAt": v2.now()}, pc, actor)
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
        with closing(sqlite3.connect(self.path)) as db:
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
        with closing(sqlite3.connect(self.path)) as db:
            db.execute("UPDATE v2_conversations SET expires=0 WHERE id=?", (corr["conversationId"],))
            db.commit()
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
        self.assertIn(caught.exception.status, (400, 403, 409))
        self.assertEqual(self.status(wid)["cursor"], 0)

    def test_blocker_details_reach_status_workflows_and_commands(self):
        wid = self.upload()["workflowId"]
        pc = self.ready_planning(wid)
        blocker = {"question": "Which supported target?", "why": "Two options are viable.",
                   "options": [{"optionId": "option-a", "label": "Use A", "consequence": "One day of work."},
                               {"optionId": "option-b", "label": "Use B", "consequence": "Requires a migration."}],
                   "recommendedOptionId": "option-a", "blockedScope": ["task list"], "partialWork": "MUST_PAUSE"}
        result = self.message(wid, "BLOCKER", blocker, pc)
        status = self.status(wid)
        workflow = next(item for item in self.call(self.desktop, "workflows", {})["workflows"] if item["workflowId"] == wid)
        command = next(item for item in self.call(self.desktop, "commands", {})["commands"]
                       if item["kind"] == "USER_DECISION_REQUIRED")
        for view in (status["pendingBlocker"], workflow["pendingBlocker"], command["payload"]):
            self.assertEqual(view["blockerMessageId"], result["blockerMessageId"])
            self.assertEqual(view["recommendedOptionId"], "option-a")
            self.assertEqual(view["options"][1]["consequence"], "Requires a migration.")

    def test_operator_gated_archive_cleanup(self):
        wid = self.upload()["workflowId"]
        corr = self.planning(wid)
        with closing(sqlite3.connect(self.path)) as db:
            db.execute("UPDATE v2_workflows SET state='WAITING_FOR_APPROVAL',resume_state='REPOSITORY_CLOSEOUT' WHERE id=?", (wid,))
            db.execute("INSERT INTO v2_repository_closeout VALUES(?,?,?)", (wid, "closeout-fixture", v2.encoded({"verified": "by test operator"})))
            db.commit()
        version = self.status(wid)["version"]
        authorized = v2.authorize_cleanup(self.path, wid, "closeout-fixture", version)
        self.assertEqual(authorized["state"], "CLEANUP_PENDING")
        command = next(c for c in self.call(self.desktop, "commands", {})["commands"] if c["kind"] == "CLEANUP_CONVERSATION")
        self.assertEqual(command["payload"]["operation"], "ARCHIVE")
        self.assertNotEqual(command["payload"]["operation"], "DELETE")
        evidence = self.mutate(wid, "record", kind="EVIDENCE", content="Observed planning chat archived")
        result = self.message(wid, "CLEANUP_RESULT", {"cleanupOperationId": command["payload"]["cleanupOperationId"],
            "conversationId": corr["conversationId"], "agentId": corr["agentId"],
            "result": "ARCHIVED", "evidenceRef": evidence["ref"]}, corr)
        self.assertEqual(result["state"], "COMPLETED")

    def initialize(self, wid, slot, actor, execution=None):
        agent = next(a for a in self.status(wid, actor)["agents"] if a["slot"] == slot)
        corr = {k: agent[k] for k in ("agentId", "conversationId", "ownershipEpoch")}
        ev = self.mutate(wid, "record", actor, kind="EVIDENCE", content="Observed exact fixture " + slot)
        self.mutate(wid, "conversation", actor, **corr, verifiedProviderReference="fixture:" + wid + ":" + slot,
                    evidenceRef=ev["ref"])
        if execution:
            corr.update({k: execution[k] for k in ("taskId", "roundId", "executionId")})
        pc = self.capture(wid, corr, "A_INITIALIZE", actor)
        self.message(wid, "INITIALIZATION_ACK", {"agentId": corr["agentId"], "conversationId": corr["conversationId"],
                     "acknowledgedIdentity": True, "waitConfirmed": True}, pc, actor)
        pc = self.capture(wid, corr, "B_INSTRUCTIONS", actor)
        self.message(wid, "INSTRUCTIONS_ACK", {"agentId": corr["agentId"], "conversationId": corr["conversationId"],
                     "instructionVersion": "1", "ready": True}, pc, actor)
        return corr

    def finish(self, wid, corr, actor):
        pc = self.capture(wid, corr, "E_FINISH", actor)
        result = self.message(wid, "FINISH_ACK", {"agentId": corr["agentId"], "executionId": corr["executionId"],
            "scopeComplete": True, "completed": ["fixture work"], "remaining": [], "limitations": [], "blockers": []},
            pc, actor)
        return pc, result["messageId"]

    def test_dependency_round_and_verified_ordered_cursor(self):
        uploaded = self.upload()
        wid = uploaded["workflowId"]
        pc = self.ready_planning(wid)
        first = {"sourceTaskKey": "first", "title": "First", "description": "First task", "dependencies": [],
                 "acceptanceCriteria": ["check"], "deliverables": ["file"], "requiredCapabilities": []}
        second = {**first, "sourceTaskKey": "second", "dependencies": ["first"]}
        accepted = self.message(wid, "TASK_LIST_SUBMITTED", {"originalInputRef": uploaded["originalInputRef"],
                                "tasks": [first, second]}, pc)
        a0 = self.initialize(wid, "A0", self.desktop)
        pc = self.capture(wid, a0, "C_WORK")
        ev = self.mutate(wid, "record", kind="EVIDENCE", content="Fixture repo preflight")
        preflight = self.message(wid, "REPOSITORY_READY", {"repository": "owner/repo", "baseBranch": "main",
            "baseCommit": "fixture", "checks": [{"name": "repo", "result": "PASS", "evidenceRef": ev["ref"]}]}, pc)
        self.assertIsNone(self.call(self.desktop, "active_task", {"workflowId": wid})["task"])
        v2.verify_preflight(self.path, wid, preflight["messageId"], preflight["version"])
        task = self.call(self.desktop, "active_task", {"workflowId": wid})["task"]
        self.assertEqual(task["taskId"], accepted["taskIds"][0])
        a0["taskId"] = task["taskId"]
        pc = self.capture(wid, a0, "C_WORK")
        rid = self.mutate(wid, "reserve", kind="ROUND", taskId=task["taskId"])["id"]
        worker = {"status": "ASSIGNED", "role": "dev", "scope": "fixture", "workPrompt": "work",
                  "acceptanceCriteria": ["check"], "deliverables": ["file"]}
        assignments = [
            {**worker, "agentSlot": "A1", "branch": "worker-one", "allowedFiles": ["src/one.py"]},
            {**worker, "agentSlot": "A2", "branch": "worker-two", "allowedFiles": ["src/two.py"], "dependencies": ["A1"]},
            *[{"agentSlot": slot, "status": "NOT_REQUIRED"} for slot in ("A3", "A4", "A5")]]
        plan = {"taskId": task["taskId"], "roundId": rid, "strategy": "fixture", "assignments": assignments}
        overlapping = [dict(a) for a in assignments]
        overlapping[1]["allowedFiles"] = ["src"]
        with self.assertRaises(v2.Rejected):
            self.message(wid, "EXECUTION_PLAN", {**plan, "assignments": overlapping}, pc)
        result = self.message(wid, "EXECUTION_PLAN", plan, pc)
        a0.update(roundId=rid, executionId=result["supervisorExecutionId"])
        finish_ids = []
        for slot in ("A1", "A2"):
            commands = self.call(self.extension, "commands", {})["commands"]
            self.assertEqual([c["payload"]["assignment"]["agentSlot"] for c in commands], [slot])
            packet = commands[0]["payload"]
            wc = self.initialize(wid, slot, self.extension, packet)
            pc = self.capture(wid, wc, "C_WORK", self.extension)
            result = self.message(wid, "WORKER_RESULT", {"agentSlot": slot, "agentId": wc["agentId"],
                "executionId": wc["executionId"], "outcome": "WORK_COMPLETE", "completed": ["fixture"],
                "remaining": [], "artifacts": [], "checks": [], "blockers": []}, pc, self.extension)
            self.assertTrue(result["finishCommandQueued"])
            finish_command = next(c for c in self.call(self.extension, "commands", {})["commands"]
                                  if c["kind"] == "WORKER_FINISH")
            self.assertEqual(finish_command["payload"]["stage"], "E_FINISH")
            self.assertEqual(finish_command["payload"]["executionId"], wc["executionId"])
            _, ack = self.finish(wid, wc, self.extension)
            finish_ids.append(ack)
        summary = self.call(self.desktop, "summary", {"workflowId": wid})
        self.assertEqual(summary["round"]["state"], "REVIEW")
        self.assertEqual([o["outcome"] for o in summary["round"]["outcomes"]],
                         ["WORK_COMPLETE", "WORK_COMPLETE", "NOT_REQUIRED", "NOT_REQUIRED", "NOT_REQUIRED"])
        pc, ack = self.finish(wid, a0, self.desktop)
        finish_ids.append(ack)
        evidence = self.mutate(wid, "record", kind="EVIDENCE", content="Fixture acceptance evidence")
        payload = {"taskId": task["taskId"], "acceptanceResults": [{"criterion": "check", "passed": True,
                   "evidenceRef": evidence["ref"]}], "finishAckMessageIds": finish_ids, "evidenceRefs": [evidence["ref"]]}
        with self.assertRaises(v2.Rejected):
            self.message(wid, "TASK_COMPLETE", {**payload, "finishAckMessageIds": finish_ids[:-1]}, pc)
        report = self.message(wid, "TASK_COMPLETE", payload, pc)
        self.assertEqual(self.status(wid)["cursor"], 0)
        self.assertIsNone(self.call(self.desktop, "active_task", {"workflowId": wid})["task"])
        v2.verify_task(self.path, wid, report["messageId"], report["version"])
        self.assertEqual(self.status(wid)["cursor"], 1)
        self.assertEqual(self.call(self.desktop, "active_task", {"workflowId": wid})["task"]["taskId"],
                         accepted["taskIds"][1])


if __name__ == "__main__":
    unittest.main()

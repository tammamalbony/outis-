"""Schema-only contract tests; not evidence of server authorization or state transitions."""
import copy
import hashlib
import json
from pathlib import Path
import unittest

from jsonschema import Draft202012Validator, FormatChecker

ROOT = Path(__file__).resolve().parents[2]
SCHEMA = ROOT / "schemas" / "agentsync-v2-message.schema.json"
NOW = "2026-11-28T20:00:00Z"
FINGERPRINT = hashlib.sha256(b"synthetic prompt").hexdigest()
SLOTS = ["A1", "A2", "A3", "A4", "A5"]
CHECK = {"name": "synthetic check", "result": "PASS", "evidenceRef": "evidence-1"}


def task(key, dependencies=()):
    return dict(sourceTaskKey=key, title=key, description="Synthetic task",
                dependencies=list(dependencies), acceptanceCriteria=["verified"],
                deliverables=["report"], requiredCapabilities=["test"])


def assignment(slot, assigned=True):
    if not assigned:
        return dict(agentSlot=slot, status="NOT_REQUIRED")
    return dict(agentSlot=slot, status="ASSIGNED", role="worker", scope="tests only",
                workPrompt="Run synthetic check", acceptanceCriteria=["verified"],
                deliverables=["report"], dependencies=[], branch="qa-" + slot,
                allowedFiles=["tests/" + slot + ".py"])


def plan(round_id="round-1", unused=True):
    return dict(taskId="task-1", roundId=round_id, strategy="independent checks",
                assignments=[assignment(s, not (unused and s == "A5")) for s in SLOTS])


def result(slot, unused=False):
    data = dict(agentSlot=slot, outcome="NOT_REQUIRED" if unused else "WORK_COMPLETE",
                completed=[], remaining=[], artifacts=[], checks=[], blockers=[])
    if not unused:
        data.update(agentId="workflow-1:" + slot + ":G1", executionId="exec-" + slot)
    return data


def envelope(kind, payload, workflow="workflow-1", client="client-extension-1",
             actor="EXTENSION", epoch=1, sequence=1):
    return dict(schemaVersion="2.0", messageId=f"{workflow}:msg-{sequence}",
                workflowId=workflow, type=kind, actor=dict(kind=actor, clientId=client),
                sentAt=NOW, idempotencyKey=f"{workflow}:request-{sequence}",
                correlation=dict(taskId="task-1", roundId="round-1", agentId="agent-1",
                                 executionId="exec-1", promptId="prompt-1",
                                 conversationId="chat-1", ownershipEpoch=epoch),
                payload=copy.deepcopy(payload))


def payloads():
    return {
        "TASK_LIST_SUBMITTED": dict(originalInputRef="input-1",
                                    tasks=[task("source-1"), task("source-2", ["source-1"])]),
        "TASK_LIST_ACCEPTED": dict(taskIds=["task-1", "task-2"], taskCount=2),
        "INITIALIZATION_ACK": dict(agentId="agent-1", conversationId="chat-1",
                                   acknowledgedIdentity=True, waitConfirmed=True),
        "INSTRUCTIONS_ACK": dict(agentId="agent-1", conversationId="chat-1",
                                 instructionVersion="v1", ready=True),
        "REPOSITORY_READY": dict(repository="example/disposable", baseBranch="main",
                                 baseCommit="a" * 40, checks=[CHECK]),
        "EXECUTION_PLAN": plan(),
        "BLOCKER": dict(question="Choose a test scope", why="Ambiguous fixture",
                        options=[dict(optionId=x, label=x, consequence="Synthetic")
                                 for x in ("option-1", "option-2")],
                        recommendedOptionId="option-1", blockedScope=["task-1"],
                        partialWork="MUST_PAUSE"),
        "USER_DECISION": dict(blockerMessageId="message-1", selectedOptionId="option-1",
                              decision="Use fixture one"),
        "PROMPT_SUBMISSION": dict(promptId="prompt-1", agentId="agent-1",
                                  conversationId="chat-1", stage="C_WORK",
                                  promptFingerprint=FINGERPRINT, submissionState="INTENDED"),
        "AGENT_RESPONSE": dict(promptId="prompt-1", agentId="agent-1",
                               conversationId="chat-1", responseRef="response-1",
                               responseFingerprint=FINGERPRINT, complete=True, capturedAt=NOW),
        "WORKER_RESULT": result("A1"),
        "ROUND_RESULT": dict(taskId="task-1", roundId="round-1",
                             outcomes=[result(s, s == "A5") for s in SLOTS], summaryRef="summary-1"),
        "FOLLOW_UP_PLAN": dict(taskId="task-1", previousRoundId="round-1",
                               nextRoundId="round-2", plan=plan("round-2")),
        "FINISH_ACK": dict(agentId="agent-1", executionId="exec-1", scopeComplete=True,
                           completed=["synthetic check"], remaining=[], limitations=[], blockers=[]),
        "TASK_COMPLETE": dict(taskId="task-1", acceptanceResults=[
            dict(criterion="verified", passed=True, evidenceRef="evidence-1")],
            finishAckMessageIds=["finish-1"], evidenceRefs=["evidence-1"]),
        "TASK_FAILED": dict(taskId="task-1", reason="Synthetic failure", remaining=["check"],
                            blockers=["blocked"]),
        "REPOSITORY_CLOSEOUT": dict(repository="example/disposable", baseBranch="main",
                                    headBranch="qa", headCommit="a" * 40, pullRequest=None,
                                    merge="NOT_AUTHORIZED", checks=[CHECK], blockers=[]),
        "CLEANUP_RESULT": dict(cleanupOperationId="cleanup-1", conversationId="chat-1",
                               agentId="agent-1", result="UNCERTAIN", evidenceRef="evidence-1"),
        "RECOVERY_REPORT": dict(scope="PROMPT", action="Inspect last user message",
                                outcome="UNCERTAIN", evidenceRefs=["evidence-1"], retryAllowed=False),
        "STATUS_REQUEST": dict(scope="WORKFLOW"),
        "STATUS_RESPONSE": dict(scope="WORKFLOW", entityId="workflow-1", state="PAUSED",
                                stateVersion=0, observedAt=NOW),
    }


class ProtocolSchemaTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.schema = json.loads(SCHEMA.read_text(encoding="utf-8"))
        Draft202012Validator.check_schema(cls.schema)
        cls.validator = Draft202012Validator(cls.schema, format_checker=FormatChecker())

    def packet(self, kind):
        return envelope(kind, payloads()[kind])

    def accepts(self, packet):
        errors = list(self.validator.iter_errors(packet))
        self.assertFalse(errors, "\n".join(str(e) for e in errors))

    def rejects(self, packet):
        self.assertTrue(list(self.validator.iter_errors(packet)), repr(packet))

    def test_every_registered_type_has_a_valid_shape_fixture(self):
        fixtures = payloads()
        self.assertEqual(set(fixtures), set(self.schema["properties"]["type"]["enum"]))
        for kind, payload in fixtures.items():
            with self.subTest(kind=kind):
                self.accepts(envelope(kind, payload))

    def test_missing_envelope_fields_and_unknown_fields(self):
        for key in ("schemaVersion", "messageId", "workflowId", "type", "actor", "sentAt", "payload"):
            with self.subTest(key=key):
                packet = self.packet("STATUS_REQUEST")
                del packet[key]
                self.rejects(packet)
        for location in ("envelope", "actor", "correlation", "payload"):
            with self.subTest(location=location):
                packet = self.packet("STATUS_REQUEST")
                target = packet if location == "envelope" else packet[location]
                target["extra"] = True
                self.rejects(packet)

    def test_invalid_version_type_id_timestamp_actor_and_epoch(self):
        for key, value in (("schemaVersion", "1.0"), ("type", "AGENT_STATUS"),
                           ("workflowId", "bad/id"), ("messageId", "x" * 201),
                           ("sentAt", "not-a-date"), ("actor", {"kind": "WORKER"}),
                           ("correlation", {"ownershipEpoch": 0})):
            with self.subTest(key=key, value=value):
                packet = self.packet("STATUS_REQUEST")
                packet[key] = value
                self.rejects(packet)

    def test_required_payload_fields_for_every_type(self):
        mapping = {
            rule["if"]["properties"]["type"]["const"]:
                rule["then"]["properties"]["payload"]["$ref"].split("/")[-1]
            for rule in self.schema["allOf"]
        }
        for kind in payloads():
            for field in self.schema["$defs"][mapping[kind]]["required"]:
                with self.subTest(kind=kind, field=field):
                    packet = self.packet(kind)
                    del packet["payload"][field]
                    self.rejects(packet)

    def test_assignment_counts_conditions_and_outcomes(self):
        for unused in (True, False):
            self.accepts(envelope("EXECUTION_PLAN", plan(unused=unused)))
        for count in (4, 6):
            packet = self.packet("EXECUTION_PLAN")
            packet["payload"]["assignments"] = [assignment(s) for s in SLOTS][:count]
            if count == 6:
                packet["payload"]["assignments"].append(assignment("A1"))
            self.rejects(packet)
        packet = self.packet("EXECUTION_PLAN")
        del packet["payload"]["assignments"][0]["workPrompt"]
        self.rejects(packet)
        self.accepts(envelope("WORKER_RESULT", result("A5", True)))
        packet = self.packet("WORKER_RESULT")
        del packet["payload"]["executionId"]
        self.rejects(packet)
        packet = self.packet("ROUND_RESULT")
        packet["payload"]["outcomes"].pop()
        self.rejects(packet)

    def test_stages_response_flags_and_cleanup_outcomes(self):
        for stage in ("A_INITIALIZE", "B_INSTRUCTIONS", "C_WORK", "D_FOLLOW_UP", "E_FINISH"):
            for state in ("INTENDED", "CONFIRMED", "UNCERTAIN", "REJECTED"):
                packet = self.packet("PROMPT_SUBMISSION")
                packet["payload"].update(stage=stage, submissionState=state)
                self.accepts(packet)
        for outcome in ("DELETED", "ARCHIVED", "PRESENT", "FAILED", "UNCERTAIN"):
            packet = self.packet("CLEANUP_RESULT")
            packet["payload"]["result"] = outcome
            self.accepts(packet)
        for complete in (True, False):
            packet = self.packet("AGENT_RESPONSE")
            packet["payload"]["complete"] = complete
            self.accepts(packet)  # False is valid shape, not successful capture.
        for kind, key, value in (("PROMPT_SUBMISSION", "stage", "SEND"),
                                 ("PROMPT_SUBMISSION", "promptFingerprint", "F" * 64),
                                 ("AGENT_RESPONSE", "responseFingerprint", "abc"),
                                 ("AGENT_RESPONSE", "capturedAt", "yesterday"),
                                 ("AGENT_RESPONSE", "complete", "true"),
                                 ("CLEANUP_RESULT", "result", "SUCCESS")):
            with self.subTest(kind=kind, key=key):
                packet = self.packet(kind)
                packet["payload"][key] = value
                self.rejects(packet)

    def test_bounds_and_unknown_payload_fields(self):
        for kind, field, value in (("TASK_LIST_SUBMITTED", "tasks", []),
                                   ("TASK_LIST_SUBMITTED", "tasks", [task("k")] * 1001),
                                   ("BLOCKER", "options", []),
                                   ("BLOCKER", "question", "x" * 20001),
                                   ("TASK_COMPLETE", "evidenceRefs", []),
                                   ("STATUS_RESPONSE", "stateVersion", -1)):
            with self.subTest(kind=kind, field=field):
                packet = self.packet(kind)
                packet["payload"][field] = value
                self.rejects(packet)
        for kind in payloads():
            with self.subTest(kind=kind):
                packet = self.packet(kind)
                packet["payload"]["unknown"] = 1
                self.rejects(packet)

    def test_schema_cannot_prove_semantics(self):
        # These must be REJECTED by the server when unauthorized/stale/invalid.
        # They deliberately PASS shape validation; never count as integration passes.
        packet = self.packet("EXECUTION_PLAN")
        packet["payload"]["assignments"][1]["agentSlot"] = "A1"  # distinct objects, duplicate slot
        self.accepts(packet)
        packet = self.packet("EXECUTION_PLAN")
        packet["payload"]["assignments"][0]["dependencies"] = ["A2"]
        packet["payload"]["assignments"][1]["dependencies"] = ["A1"]
        self.accepts(packet)
        packet = self.packet("BLOCKER")
        packet["payload"]["recommendedOptionId"] = "missing-option"
        self.accepts(packet)
        packet = self.packet("TASK_COMPLETE")
        packet["payload"]["acceptanceResults"][0]["passed"] = False
        self.accepts(packet)
        packet = self.packet("STATUS_REQUEST")
        packet["actor"]["clientId"] = "client-other"
        packet["correlation"]["ownershipEpoch"] = 99
        self.accepts(packet)

    def test_multi_client_retry_shapes_not_authority(self):
        first = envelope("STATUS_REQUEST", {"scope": "WORKFLOW"})
        second = envelope("STATUS_REQUEST", {"scope": "WORKFLOW"},
                          workflow="workflow-2", client="client-extension-2", epoch=2)
        replay = copy.deepcopy(first)
        conflict = copy.deepcopy(first)
        conflict["payload"]["scope"] = "TASK"
        for packet in (first, second, replay, conflict):
            self.accepts(packet)
        self.assertNotEqual(first["workflowId"], second["workflowId"])
        self.assertNotEqual(first["actor"]["clientId"], second["actor"]["clientId"])
        self.assertEqual(first["idempotencyKey"], conflict["idempotencyKey"])
        self.assertNotEqual(first["payload"], conflict["payload"])
        # Expected server outcomes (pending): duplicate returns prior result;
        # conflicting replay rejects; foreign client cannot access first workflow.


if __name__ == "__main__":
    unittest.main()

"""AgentSync v2 foundation. Legacy bridge tables and credentials are separate."""
from contextlib import contextmanager
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import sqlite3
import time
import uuid


class Rejected(Exception):
    def __init__(self, code, path, message, status=400):
        self.status = status
        self.error = {"code": code, "path": path, "message": message}
        super().__init__(message)


def need(condition, path, message, code="INVALID", status=400):
    if not condition:
        raise Rejected(code, path, message, status)


def uid():
    return str(uuid.uuid4())


def digest(value):
    return hashlib.sha256(value.encode("utf-8")).hexdigest()


def encoded(value):
    return json.dumps(value, sort_keys=True, ensure_ascii=False, separators=(",", ":"), allow_nan=False)


def now():
    return datetime.now(timezone.utc).isoformat()


def string(value, path, maximum=200):
    need(isinstance(value, str) and bool(value.strip()) and len(value) <= maximum,
         path, "Expected nonempty bounded string")
    return value


def fields(value, required, optional=()):
    need(isinstance(value, dict), "$", "Expected object")
    need(set(required) <= set(value) <= set(required) | set(optional), "$", "Missing or unexpected fields")


def limit(name, default):
    value = int(os.environ.get("AGENTSYNC_V2_" + name, default))
    if value < 1:
        raise RuntimeError("Invalid AgentSync v2 limit")
    return value


DDL = (
    "CREATE TABLE IF NOT EXISTS v2_schema (id INTEGER PRIMARY KEY CHECK(id=1), version INTEGER NOT NULL)",
    "CREATE TABLE IF NOT EXISTS v2_enrollment (digest TEXT PRIMARY KEY, kind TEXT NOT NULL, expires REAL NOT NULL)",
    "CREATE TABLE IF NOT EXISTS v2_clients (id TEXT PRIMARY KEY, kind TEXT NOT NULL, installation TEXT NOT NULL, token_hash TEXT NOT NULL UNIQUE, seen REAL NOT NULL, revoked INTEGER NOT NULL DEFAULT 0, UNIQUE(kind,installation))",
    "CREATE TABLE IF NOT EXISTS v2_workflows (id TEXT PRIMARY KEY, uploader TEXT NOT NULL, desktop TEXT NOT NULL, input_ref TEXT NOT NULL UNIQUE, repository TEXT NOT NULL, base_branch TEXT NOT NULL, context TEXT NOT NULL, state TEXT NOT NULL, resume_state TEXT, version INTEGER NOT NULL, cursor INTEGER NOT NULL DEFAULT 0)",
    "CREATE TABLE IF NOT EXISTS v2_inputs (id TEXT PRIMARY KEY, workflow_id TEXT NOT NULL UNIQUE, body TEXT NOT NULL)",
    "CREATE TABLE IF NOT EXISTS v2_tasks (id TEXT PRIMARY KEY, workflow_id TEXT NOT NULL, position INTEGER NOT NULL, source_key TEXT NOT NULL, body TEXT NOT NULL, state TEXT NOT NULL, UNIQUE(workflow_id,position), UNIQUE(workflow_id,source_key))",
    "CREATE TABLE IF NOT EXISTS v2_commands (id TEXT PRIMARY KEY, client_id TEXT NOT NULL, workflow_id TEXT NOT NULL, kind TEXT NOT NULL, body TEXT NOT NULL, acked INTEGER NOT NULL DEFAULT 0)",
    "CREATE TABLE IF NOT EXISTS v2_events (id INTEGER PRIMARY KEY AUTOINCREMENT, workflow_id TEXT NOT NULL, actor TEXT NOT NULL, kind TEXT NOT NULL, version INTEGER NOT NULL, created TEXT NOT NULL, body TEXT NOT NULL)",
    "CREATE TABLE IF NOT EXISTS v2_requests (client_id TEXT NOT NULL, operation TEXT NOT NULL, key TEXT NOT NULL, fingerprint TEXT NOT NULL, result TEXT NOT NULL, PRIMARY KEY(client_id,operation,key))",
    "CREATE TABLE IF NOT EXISTS v2_reservations (id TEXT PRIMARY KEY, workflow_id TEXT NOT NULL, client_id TEXT NOT NULL, kind TEXT NOT NULL)",
    "CREATE TABLE IF NOT EXISTS v2_messages (id TEXT PRIMARY KEY, workflow_id TEXT NOT NULL, client_id TEXT NOT NULL, body TEXT NOT NULL)",
    "CREATE TABLE IF NOT EXISTS v2_records (id TEXT PRIMARY KEY, workflow_id TEXT NOT NULL, client_id TEXT NOT NULL, kind TEXT NOT NULL, body TEXT NOT NULL, fingerprint TEXT NOT NULL)",
    "CREATE TABLE IF NOT EXISTS v2_blockers (id TEXT PRIMARY KEY, workflow_id TEXT NOT NULL, body TEXT NOT NULL, decision TEXT)",
    "CREATE INDEX IF NOT EXISTS v2_command_owner ON v2_commands(client_id,acked)",
    "CREATE INDEX IF NOT EXISTS v2_event_workflow ON v2_events(workflow_id,id)",
)


@contextmanager
def transaction(path):
    db = sqlite3.connect(path, timeout=10)
    db.row_factory = sqlite3.Row
    try:
        db.execute("BEGIN IMMEDIATE")
        db.execute(DDL[0])
        db.execute("INSERT OR IGNORE INTO v2_schema VALUES(1,1)")
        if db.execute("SELECT version FROM v2_schema WHERE id=1").fetchone()[0] != 1:
            raise RuntimeError("Unsupported v2 database version")
        for statement in DDL[1:]:
            db.execute(statement)
        yield db
        db.commit()
    except BaseException:
        db.rollback()
        raise
    finally:
        db.close()


def issue_enrollment(path, kind):
    """Trusted local operator only; not exposed through HTTP or MCP."""
    need(kind in ("DESKTOP", "EXTENSION"), "kind", "Unknown client kind")
    code = secrets.token_urlsafe(32)
    with transaction(path) as db:
        db.execute("DELETE FROM v2_enrollment WHERE expires < ?", (time.time(),))
        db.execute("INSERT INTO v2_enrollment VALUES(?,?,?)",
                   (digest(code), kind, time.time() + 600))
    return code


def revoke_client(path, client_id):
    """Trusted local operator only. Does not transfer any ownership."""
    with transaction(path) as db:
        db.execute("UPDATE v2_clients SET revoked=1 WHERE id=?", (client_id,))


def register(db, body):
    fields(body, ("kind", "installationId", "code"))
    kind = body["kind"]
    installation = string(body["installationId"], "installationId")
    code = string(body["code"], "code")
    grant = db.execute("SELECT * FROM v2_enrollment WHERE digest=?", (digest(code),)).fetchone()
    need(grant and grant["kind"] == kind and grant["expires"] >= time.time(),
         "code", "Invalid enrollment grant", "UNAUTHENTICATED", 401)
    need(not db.execute("SELECT 1 FROM v2_clients WHERE kind=? AND installation=?",
                        (kind, installation)).fetchone(), "installationId",
         "Installation already enrolled; operator recovery required", "CONFLICT", 409)
    client, token = uid(), secrets.token_urlsafe(32)
    db.execute("DELETE FROM v2_enrollment WHERE digest=?", (digest(code),))
    db.execute("INSERT INTO v2_clients VALUES(?,?,?,?,?,0)",
               (client, kind, installation, digest(token), time.time()))
    return {"clientId": client, "token": token}


def auth(db, token):
    need(isinstance(token, str) and 0 < len(token) <= 256, "authorization",
         "Bearer credential required", "UNAUTHENTICATED", 401)
    client = db.execute("SELECT * FROM v2_clients WHERE token_hash=? AND revoked=0",
                        (digest(token),)).fetchone()
    need(client, "authorization", "Invalid credential", "UNAUTHENTICATED", 401)
    return client


def member(db, client, workflow_id, desktop=False):
    w = db.execute("SELECT * FROM v2_workflows WHERE id=?", (workflow_id,)).fetchone()
    need(w and (client["id"] == w["desktop"] or
                (not desktop and client["id"] == w["uploader"])),
         "workflowId", "Workflow access denied", "FORBIDDEN", 403)
    return w


def event(db, w, actor, kind, body):
    db.execute("INSERT INTO v2_events(workflow_id,actor,kind,version,created,body) VALUES(?,?,?,?,?,?)",
               (w["id"], actor, kind, w["version"], now(), encoded(body)))


def update(db, w, actor, state, kind, body, resume=None):
    db.execute("UPDATE v2_workflows SET state=?,resume_state=?,version=version+1 WHERE id=?",
               (state, resume, w["id"]))
    current = db.execute("SELECT * FROM v2_workflows WHERE id=?", (w["id"],)).fetchone()
    event(db, current, actor, kind, body)
    return current


def expected(w, body):
    version = body.get("expectedVersion")
    need(type(version) is int and version == w["version"], "expectedVersion",
         "Refresh workflow state", "STALE_VERSION", 409)


def enqueue(db, client_id, workflow_id, kind, body):
    command = uid()
    db.execute("INSERT INTO v2_commands VALUES(?,?,?,?,?,0)",
               (command, client_id, workflow_id, kind, encoded(body)))
    return command


def upload(db, client, body):
    fields(body, ("idempotencyKey", "todo", "repository", "baseBranch", "instructions", "policy"))
    need(client["kind"] == "EXTENSION", "actor", "Extension required", "FORBIDDEN", 403)
    fields(body["todo"], ("name", "content"))
    string(body["todo"]["name"], "todo.name", 260)
    string(body["todo"]["content"], "todo.content", 300000)
    repository = string(body["repository"], "repository", 500)
    branch = string(body["baseBranch"], "baseBranch", 200)
    need(isinstance(body["instructions"], str) and len(body["instructions"]) <= 20000,
         "instructions", "Expected bounded string")
    # Policy is stored as untrusted context; it never authorizes external actions.
    need(isinstance(body["policy"], dict), "policy", "Expected policy object")
    active = "state NOT IN ('COMPLETED','CANCELLED','FAILED')"
    need(db.execute("SELECT count(*) FROM v2_workflows WHERE " + active).fetchone()[0]
         < limit("MAX_WORKFLOWS", 4), "workflow", "Server capacity reached", "CAPACITY", 429)
    need(db.execute("SELECT count(*) FROM v2_workflows WHERE uploader=? AND " + active,
                    (client["id"],)).fetchone()[0] < limit("MAX_PER_CLIENT", 2),
         "workflow", "Client capacity reached", "CAPACITY", 429)
    need(not db.execute("SELECT 1 FROM v2_workflows WHERE lower(repository)=lower(?) AND " + active,
                        (repository,)).fetchone(), "repository", "Repository already active", "CAPACITY", 429)
    candidates = db.execute("SELECT * FROM v2_clients WHERE kind='DESKTOP' AND revoked=0 AND seen>=? ORDER BY id",
                            (time.time() - limit("STALE_SECONDS", 60),)).fetchall()
    desktop = next((c for c in candidates if db.execute(
        "SELECT count(*) FROM v2_workflows WHERE desktop=? AND " + active, (c["id"],)
    ).fetchone()[0] < limit("MAX_PER_CLIENT", 2)), None)
    need(desktop, "desktop", "No available Desktop; retry upload after heartbeat", "CAPACITY", 429)
    wid, ref = uid(), uid()
    context = {k: body[k] for k in ("instructions", "policy")}
    db.execute("INSERT INTO v2_workflows VALUES(?,?,?,?,?,?,?,?,?,1,0)",
               (wid, client["id"], desktop["id"], ref, repository, branch, encoded(context),
                "PREPARING_TASK_LIST", None))
    db.execute("INSERT INTO v2_inputs VALUES(?,?,?)", (ref, wid, encoded(body["todo"])))
    w = member(db, client, wid)
    event(db, w, client["id"], "TODO_UPLOADED", {"originalInputRef": ref})
    enqueue(db, desktop["id"], wid, "PREPARE_TASK_LIST",
            {"workflowId": wid, "originalInputRef": ref, "todo": body["todo"],
             "repository": repository, "baseBranch": branch, **context})
    return {"workflowId": wid, "originalInputRef": ref, "version": 1}


def validate_message(message):
    # Fail closed if dependency/schema is unavailable, especially packaged legacy builds.
    try:
        from jsonschema import Draft202012Validator, FormatChecker
        schema_path = Path(__file__).resolve().parents[2] / "schemas" / "agentsync-v2-message.schema.json"
        schema = json.loads(schema_path.read_text(encoding="utf-8"))
        validator = Draft202012Validator(schema, format_checker=FormatChecker())
    except (ImportError, OSError, ValueError):
        raise Rejected("SCHEMA_UNAVAILABLE", "$", "Install jsonschema and the shared schema", 503) from None
    error = next(validator.iter_errors(message), None)
    if error:
        # Do not echo untrusted message values or secrets.
        raise Rejected("SCHEMA_INVALID", ".".join(map(str, error.absolute_path)) or "$",
                       "Packet does not match the v2 schema")


def apply_message(db, client, body):
    fields(body, ("idempotencyKey", "expectedVersion", "message"))
    m = body["message"]
    validate_message(m)
    need(m.get("idempotencyKey") == body["idempotencyKey"], "idempotencyKey", "Envelope key must match")
    w = member(db, client, m["workflowId"], desktop=True)
    expected(w, body)
    need(m["actor"] == {"kind": "DESKTOP", "clientId": client["id"]},
         "actor", "Trusted Desktop transport identity required", "FORBIDDEN", 403)
    mid, p, kind = m["messageId"], m["payload"], m["type"]
    reserved = db.execute("SELECT * FROM v2_reservations WHERE id=?", (mid,)).fetchone()
    need(reserved and reserved["client_id"] == client["id"] and reserved["workflow_id"] == w["id"]
         and reserved["kind"] == "MESSAGE", "messageId", "Unknown message reservation", "FORBIDDEN", 403)
    need(not db.execute("SELECT 1 FROM v2_messages WHERE id=?", (mid,)).fetchone(),
         "messageId", "Message already consumed", "CONFLICT", 409)
    need(not m.get("correlation"), "correlation", "Only workflow-level packets supported in this slice")
    if kind == "TASK_LIST_SUBMITTED":
        need(w["state"] == "PREPARING_TASK_LIST", "type", "Planning not active", "CONFLICT", 409)
        need(p["originalInputRef"] == w["input_ref"], "payload.originalInputRef", "Input mismatch")
        prior, ids = set(), []
        for i, task in enumerate(p["tasks"]):
            key = task["sourceTaskKey"]
            need(key not in prior and set(task["dependencies"]) <= prior,
                 f"payload.tasks.{i}", "Duplicate key or dependency must precede task")
            need(task["acceptanceCriteria"] and task["deliverables"],
                 f"payload.tasks.{i}", "Criteria and deliverables required")
            need(len(set(task["acceptanceCriteria"])) == len(task["acceptanceCriteria"]),
                 f"payload.tasks.{i}", "Duplicate acceptance criteria")
            ctx = task.get("repositoryContext", {})
            need(ctx.get("repository", w["repository"]) == w["repository"] and
                 ctx.get("baseBranch", w["base_branch"]) == w["base_branch"],
                 f"payload.tasks.{i}.repositoryContext", "Repository context mismatch")
            prior.add(key)
            tid = uid()
            ids.append(tid)
            db.execute("INSERT INTO v2_tasks VALUES(?,?,?,?,?,?)",
                       (tid, w["id"], i, key, encoded(task), "PENDING"))
        w = update(db, w, client["id"], "TASK_LIST_READY", "TASK_LIST_ACCEPTED", {"taskIds": ids})
        result = {"taskIds": ids, "taskCount": len(ids)}
    elif kind == "BLOCKER":
        need(w["state"] == "PREPARING_TASK_LIST", "type", "Only planning blockers supported", "CONFLICT", 409)
        options = {option["optionId"] for option in p["options"]}
        need(len(options) == len(p["options"]) and p["recommendedOptionId"] in options,
             "payload.options", "Duplicate options or invalid recommendation")
        db.execute("INSERT INTO v2_blockers VALUES(?,?,?,NULL)", (mid, w["id"], encoded(p)))
        w = update(db, w, client["id"], "WAITING_FOR_USER", "BLOCKER_RAISED",
                   {"blockerMessageId": mid}, w["state"])
        result = {"blockerMessageId": mid}
    elif kind == "USER_DECISION":
        need(w["state"] == "WAITING_FOR_USER", "type", "No active planning blocker", "CONFLICT", 409)
        blocker = db.execute("SELECT * FROM v2_blockers WHERE id=? AND workflow_id=? AND decision IS NULL",
                             (p["blockerMessageId"], w["id"])).fetchone()
        need(blocker and p["selectedOptionId"] in {o["optionId"] for o in json.loads(blocker["body"])["options"]},
             "payload.selectedOptionId", "Unknown blocker or option")
        db.execute("UPDATE v2_blockers SET decision=? WHERE id=?", (encoded(p), blocker["id"]))
        w = update(db, w, client["id"], w["resume_state"], "USER_DECISION_RECORDED",
                   {"blockerMessageId": blocker["id"]})
        enqueue(db, client["id"], w["id"], "PLANNING_DECISION", p)
        result = {}
    else:
        raise Rejected("NOT_IMPLEMENTED", "type", "Message not supported; no transition applied", 501)
    db.execute("INSERT INTO v2_messages VALUES(?,?,?,?)", (mid, w["id"], client["id"], encoded(m)))
    return {"messageId": mid, "version": w["version"], "state": w["state"], **result}


def snapshot(w):
    return {"workflowId": w["id"], "state": w["state"], "version": w["version"],
            "cursor": w["cursor"], "repository": w["repository"], "baseBranch": w["base_branch"]}


def run(db, client, operation, body):
    if operation == "upload":
        return upload(db, client, body)
    if operation == "heartbeat":
        fields(body, ())
        db.execute("UPDATE v2_clients SET seen=? WHERE id=?", (time.time(), client["id"]))
        return {"clientId": client["id"], "connectivity": "ONLINE"}
    if operation == "workflows":
        fields(body, ())
        rows = db.execute("SELECT * FROM v2_workflows WHERE uploader=? OR desktop=? ORDER BY rowid DESC LIMIT 100",
                          (client["id"], client["id"]))
        return {"workflows": [snapshot(w) for w in rows]}
    if operation == "commands":
        fields(body, (), ("limit",))
        count = body.get("limit", 10)
        need(type(count) is int and 1 <= count <= 10, "limit", "Expected 1–10")
        rows = db.execute("""SELECT c.* FROM v2_commands c JOIN v2_workflows w ON w.id=c.workflow_id
            WHERE c.client_id=? AND c.acked=0 AND w.state NOT IN
            ('PAUSED','WAITING_FOR_USER','CANCELLED','FAILED','RECOVERING') ORDER BY c.rowid LIMIT ?""",
                          (client["id"], count))
        return {"commands": [{"commandId": c["id"], "workflowId": c["workflow_id"],
                              "kind": c["kind"], "payload": json.loads(c["body"])} for c in rows]}
    if operation == "ack":
        fields(body, ("commandId", "idempotencyKey"))
        row = db.execute("SELECT 1 FROM v2_commands WHERE id=? AND client_id=?",
                         (body["commandId"], client["id"])).fetchone()
        need(row, "commandId", "Command access denied", "FORBIDDEN", 403)
        db.execute("UPDATE v2_commands SET acked=1 WHERE id=?", (body["commandId"],))
        return {"acknowledged": True}
    if operation == "message":
        return apply_message(db, client, body)
    if operation in ("status", "active_task", "summary"):
        fields(body, ("workflowId",))
        w = member(db, client, body["workflowId"], desktop=operation != "status")
        if operation == "status":
            return snapshot(w)
        # No task can be released until readiness and acceptance gates are implemented.
        return {**snapshot(w), "task": None, "reason": "EXECUTION_NOT_IMPLEMENTED"}
    if operation == "reserve":
        fields(body, ("workflowId", "kind", "idempotencyKey", "expectedVersion"))
        w = member(db, client, body["workflowId"], desktop=True)
        expected(w, body)
        need(body["kind"] == "MESSAGE", "kind", "Only MESSAGE reservation implemented")
        ref = uid()
        db.execute("INSERT INTO v2_reservations VALUES(?,?,?,?)", (ref, w["id"], client["id"], body["kind"]))
        return {"id": ref, "version": w["version"]}
    if operation == "record":
        fields(body, ("workflowId", "kind", "content", "idempotencyKey", "expectedVersion"))
        w = member(db, client, body["workflowId"])
        expected(w, body)
        need(body["kind"] == "EVIDENCE", "kind", "Prompt/response records require conversation fencing")
        content = string(body["content"], "content", 20000)
        ref, fingerprint = uid(), digest(content)
        db.execute("INSERT INTO v2_records VALUES(?,?,?,?,?,?)",
                   (ref, w["id"], client["id"], body["kind"], content, fingerprint))
        return {"ref": ref, "fingerprint": fingerprint, "version": w["version"]}
    if operation == "control":
        fields(body, ("workflowId", "action", "idempotencyKey", "expectedVersion"))
        w = member(db, client, body["workflowId"], desktop=True)
        expected(w, body)
        action = body["action"]
        if action == "PAUSE" and w["state"] in ("PREPARING_TASK_LIST", "TASK_LIST_READY"):
            w = update(db, w, client["id"], "PAUSED", "WORKFLOW_PAUSED", {}, w["state"])
        elif action == "RESUME" and w["state"] == "PAUSED":
            w = update(db, w, client["id"], w["resume_state"], "WORKFLOW_RESUMED", {})
        elif action == "STOP" and w["state"] not in ("COMPLETED", "FAILED", "CANCELLED"):
            w = update(db, w, client["id"], "CANCELLED", "WORKFLOW_CANCELLED", {})
        else:
            raise Rejected("CONFLICT", "action", "Unsupported state transition", 409)
        return snapshot(w)
    raise Rejected("NOT_IMPLEMENTED", "operation", "Operation not supported", 501)


MUTATIONS = {"upload", "ack", "reserve", "record", "message", "control"}


def dispatch(path, operation, body, token=None):
    """One transaction for auth, idempotency, state, evidence and queue."""
    need(isinstance(body, dict), "$", "Expected object")
    need(len(encoded(body).encode("utf-8")) <= 300 * 1024, "$", "Request too large")
    with transaction(path) as db:
        if operation == "register":
            return {"ok": True, **register(db, body)}
        client = auth(db, token)
        if operation in MUTATIONS:
            key = string(body.get("idempotencyKey"), "idempotencyKey")
            fingerprint = digest(encoded(body))
            prior = db.execute("SELECT * FROM v2_requests WHERE client_id=? AND operation=? AND key=?",
                               (client["id"], operation, key)).fetchone()
            if prior:
                need(prior["fingerprint"] == fingerprint, "idempotencyKey",
                     "Key reused for different request", "CONFLICT", 409)
                return json.loads(prior["result"])
            result = {"ok": True, **run(db, client, operation, body)}
            db.execute("INSERT INTO v2_requests VALUES(?,?,?,?,?)",
                       (client["id"], operation, key, fingerprint, encoded(result)))
            return result
        return {"ok": True, **run(db, client, operation, body)}


if __name__ == "__main__":
    import argparse
    parser = argparse.ArgumentParser(description="Local v2 operator enrollment; use only on intended database")
    parser.add_argument("--db", required=True)
    sub = parser.add_subparsers(dest="action", required=True)
    enroll = sub.add_parser("enroll")
    enroll.add_argument("kind", choices=["DESKTOP", "EXTENSION"])
    revoke = sub.add_parser("revoke")
    revoke.add_argument("client_id")
    args = parser.parse_args()
    if args.action == "enroll":
        print(issue_enrollment(args.db, args.kind))
    else:
        revoke_client(args.db, args.client_id)

"""Persistent intake and Desktop chat registration for AgentSync 2."""
from contextlib import closing
import json
import re
import sqlite3


def connect(path):
    db = sqlite3.connect(path, timeout=10)
    db.row_factory = sqlite3.Row
    db.execute("""CREATE TABLE IF NOT EXISTS workflow_batches (
        id TEXT PRIMARY KEY, body TEXT NOT NULL
    )""")
    db.execute("""CREATE TABLE IF NOT EXISTS workflow_desktop_chats (
        batch_id TEXT NOT NULL, agent_id TEXT NOT NULL, name TEXT NOT NULL,
        reference TEXT, PRIMARY KEY (batch_id, agent_id)
    )""")
    db.execute("""CREATE TABLE IF NOT EXISTS workflow_repository_ready (
        batch_id TEXT PRIMARY KEY, confirmation TEXT NOT NULL
    )""")
    return db


def require_text(value, field, maximum):
    if not isinstance(value, str) or not value.strip() or len(value) > maximum:
        raise ValueError(f"{field} must be nonempty text (max {maximum} characters)")
    return value.strip()


def import_batch(path, payload):
    if not isinstance(payload, dict):
        raise ValueError("batch must be an object")
    batch_id = require_text(payload.get("batch_id"), "batch_id", 100)
    files, tasks, chats = (payload.get(key) for key in ("files", "tasks", "desktop_chats"))
    if not isinstance(files, list) or not 1 <= len(files) <= 100:
        raise ValueError("provide between 1 and 100 files")
    if not isinstance(tasks, list) or not 1 <= len(tasks) <= 1000:
        raise ValueError("provide between 1 and 1000 ordered tasks")
    if not isinstance(chats, dict) or any(not re.fullmatch(r"A[0-5]", agent) for agent in chats):
        raise ValueError("desktop_chats must map agent IDs A0–A5 to exact chat names")
    names = {agent: require_text(name, "chat name", 200) for agent, name in chats.items()}
    if len({name.casefold() for name in names.values()}) != len(names):
        raise ValueError("Desktop chat names must be unique within a batch")
    for file in files:
        if not isinstance(file, dict):
            raise ValueError("each file must be an object")
        require_text(file.get("name"), "file name", 260)
        require_text(file.get("content"), "file content", 300000)
    task_ids = set()
    for task in tasks:
        if not isinstance(task, dict):
            raise ValueError("each task must be an object")
        task_id = require_text(task.get("id"), "task ID", 100)
        require_text(task.get("prompt"), "task prompt", 300000)
        if task_id in task_ids:
            raise ValueError("task IDs must be unique within a batch")
        task_ids.add(task_id)

    body = json.dumps({"files": files, "tasks": tasks, "desktop_chats": names}, sort_keys=True)
    with closing(connect(path)) as db, db:
        db.execute("BEGIN IMMEDIATE")
        existing = db.execute("SELECT body FROM workflow_batches WHERE id=?", (batch_id,)).fetchone()
        if existing and existing["body"] != body:
            raise ValueError("batch_id was already used for different content")
        if not existing:
            db.execute("INSERT INTO workflow_batches VALUES (?, ?)", (batch_id, body))
            db.executemany(
                "INSERT INTO workflow_desktop_chats (batch_id, agent_id, name) VALUES (?, ?, ?)",
                [(batch_id, agent_id, name) for agent_id, name in names.items()],
            )
    return {"batch_id": batch_id, "accepted": True, "task_count": len(tasks),
            "first_task_id": tasks[0]["id"]}


def pending_desktop_chats(path):
    with closing(connect(path)) as db:
        return [dict(row) for row in db.execute("""
            SELECT batch_id, agent_id, name FROM workflow_desktop_chats
            WHERE reference IS NULL AND agent_id = 'A0' ORDER BY rowid LIMIT 100
        """)]


def acknowledge_desktop_chat(path, payload):
    if not isinstance(payload, dict) or payload.get("initialization_confirmed") is not True:
        raise ValueError("explicit initialization confirmation is required")
    batch_id = require_text(payload.get("batch_id"), "batch_id", 100)
    agent_id = require_text(payload.get("agent_id"), "agent_id", 10)
    name = require_text(payload.get("name"), "verified name", 200)
    reference = require_text(payload.get("reference", name), "chat reference", 2048)
    with closing(connect(path)) as db, db:
        db.execute("BEGIN IMMEDIATE")
        row = db.execute("""
            SELECT name, reference FROM workflow_desktop_chats WHERE batch_id=? AND agent_id=?
        """, (batch_id, agent_id)).fetchone()
        if not row or row["name"] != name or agent_id != "A0":
            raise ValueError("no matching Desktop initialization command")
        if row["reference"] not in (None, reference):
            raise ValueError("a different chat is already registered for this agent")
        db.execute("""
            UPDATE workflow_desktop_chats SET reference=? WHERE batch_id=? AND agent_id=?
        """, (reference, batch_id, agent_id))
    return {"recorded": True, "batch_id": batch_id, "agent_id": agent_id}


def a0_task(path, chat_name, repository_confirmation=None):
    name = require_text(chat_name, "registered A0 chat name", 200)
    if repository_confirmation is not None:
        repository_confirmation = require_text(repository_confirmation, "repository confirmation", 2000)
    with closing(connect(path)) as db, db:
        db.execute("BEGIN IMMEDIATE")
        matches = db.execute("""
            SELECT chats.batch_id, chats.reference, batches.body, ready.confirmation
            FROM workflow_desktop_chats AS chats
            JOIN workflow_batches AS batches ON batches.id = chats.batch_id
            LEFT JOIN workflow_repository_ready AS ready ON ready.batch_id = chats.batch_id
            WHERE chats.agent_id = 'A0' AND chats.name = ? LIMIT 2
        """, (name,)).fetchall()
        if len(matches) != 1:
            raise ValueError("no unique batch matches the exact registered A0 chat name")
        batch = matches[0]
        result = {"batch_id": batch["batch_id"]}
        if batch["reference"] is None:
            if repository_confirmation is not None:
                raise ValueError("Desktop must record A0 initialization first")
            return {**result, "state": "awaiting_desktop_initialization"}
        if repository_confirmation is not None:
            db.execute("""
                INSERT INTO workflow_repository_ready VALUES (?, ?)
                ON CONFLICT(batch_id) DO UPDATE SET confirmation=excluded.confirmation
            """, (batch["batch_id"], repository_confirmation))
            return {**result, "state": "repository_ready"}
        if batch["confirmation"] is None:
            return {**result, "state": "awaiting_repository_confirmation"}
        task = json.loads(batch["body"])["tasks"][0]
        return {**result, "state": "task_available",
                "task": {"id": task["id"], "prompt": task["prompt"]}}

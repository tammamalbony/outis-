"""Create a synthetic pre-v2 database in a new path, never the user's actual store.

DDL is from main a6f5e7b, workflow.py:connect and server.py:init_db.
Legacy input is intentionally not assumed to be authorized canonical v2 state.
"""
import argparse
from contextlib import closing
import hashlib
import json
from pathlib import Path
import sqlite3

NOW = "2026-11-28T20:00:00Z"
INSTALLATION = "11111111-1111-4111-8111-111111111111"
TOKEN_HASH = hashlib.sha256(b"synthetic-nonproduction-token").hexdigest()


def batch(name):
    return dict(files=[dict(name="TODO.md", content="# Synthetic TODO\n\nUnicode: café\n")],
                tasks=[dict(id="task-1", prompt="First task"), dict(id="task-2", prompt="Second task")],
                desktop_chats={f"A{i}": f"fixture-{name}-A{i}" for i in range(6)})


def seed(path):
    path = Path(path)
    # Exclusive creation: never overwrite existing databases, even if empty.
    with path.open("xb"):
        pass
    try:
        with closing(sqlite3.connect(path)) as db, db:
            db.executescript("""
                CREATE TABLE workflow_batches (id TEXT PRIMARY KEY, body TEXT NOT NULL);
                CREATE TABLE workflow_desktop_chats (
                    batch_id TEXT NOT NULL, agent_id TEXT NOT NULL, name TEXT NOT NULL,
                    reference TEXT, PRIMARY KEY (batch_id, agent_id));
                CREATE TABLE workflow_repository_ready (
                    batch_id TEXT PRIMARY KEY, confirmation TEXT NOT NULL);
                CREATE TABLE subscriptions (id TEXT PRIMARY KEY, name TEXT NOT NULL,
                    arguments_json TEXT NOT NULL, url TEXT NOT NULL, secret TEXT NOT NULL,
                    expires_at TEXT NOT NULL, active INTEGER NOT NULL DEFAULT 1);
                CREATE TABLE event_queue (event_id TEXT PRIMARY KEY, data_json TEXT NOT NULL,
                    created_at TEXT NOT NULL, processed INTEGER NOT NULL DEFAULT 0,
                    delivery_status TEXT NOT NULL DEFAULT 'pending');
                CREATE TABLE messages (id INTEGER PRIMARY KEY CHECK(id=1),
                    message TEXT NOT NULL, received_at TEXT NOT NULL);
                CREATE TABLE activity (id INTEGER PRIMARY KEY AUTOINCREMENT,
                    occurred_at TEXT NOT NULL, action TEXT NOT NULL, detail TEXT NOT NULL);
                CREATE TABLE server_state (id INTEGER PRIMARY KEY CHECK(id=1),
                    started_at TEXT NOT NULL, last_seen TEXT NOT NULL);
                CREATE TABLE extension_inbox (id INTEGER PRIMARY KEY AUTOINCREMENT,
                    kind TEXT NOT NULL, name TEXT, payload_json TEXT NOT NULL, created_at TEXT NOT NULL);
                CREATE TABLE extension_outbox (id INTEGER PRIMARY KEY AUTOINCREMENT,
                    kind TEXT NOT NULL, name TEXT, payload_json TEXT NOT NULL, created_at TEXT NOT NULL,
                    acknowledged INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE extension_auth (id INTEGER PRIMARY KEY CHECK(id=1),
                    pairing_hash TEXT, pairing_expires TEXT, pairing_used INTEGER NOT NULL DEFAULT 0,
                    token_hash TEXT, paired_at TEXT, last_seen TEXT, heartbeat_at TEXT, installation_id TEXT);
                CREATE TABLE extension_registrations (installation_id TEXT PRIMARY KEY,
                    extension_id TEXT NOT NULL, version TEXT NOT NULL, paired_at TEXT NOT NULL,
                    last_seen TEXT NOT NULL, heartbeat_at TEXT, diagnostic_at TEXT);
            """)
            for batch_id in ("legacy-one", "legacy-two"):
                body = batch(batch_id)
                db.execute("INSERT INTO workflow_batches VALUES (?,?)",
                           (batch_id, json.dumps(body, sort_keys=True)))
                db.executemany("INSERT INTO workflow_desktop_chats VALUES (?,?,?,?)", [
                    (batch_id, slot, title,
                     "https://chatgpt.com/c/synthetic-fixture" if batch_id == "legacy-one" and slot == "A0" else None)
                    for slot, title in body["desktop_chats"].items()
                ])
            db.execute("INSERT INTO workflow_repository_ready VALUES (?,?)",
                       ("legacy-one", "Synthetic historical confirmation; not v2 evidence"))
            db.execute("INSERT INTO extension_auth (id,pairing_used,token_hash,paired_at,last_seen,heartbeat_at,installation_id) VALUES (1,1,?,?,?,?,?)",
                       (TOKEN_HASH, NOW, NOW, NOW, INSTALLATION))
            db.execute("INSERT INTO extension_registrations VALUES (?,?,?,?,?,?,?)",
                       (INSTALLATION, "a" * 32, "0.2.0", NOW, NOW, NOW, None))
            db.execute("INSERT INTO messages VALUES (1,?,?)", ("Synthetic last message", NOW))
            db.execute("INSERT INTO extension_inbox(kind,name,payload_json,created_at) VALUES (?,?,?,?)",
                       ("message", None, json.dumps("synthetic inbound"), NOW))
            db.executemany("INSERT INTO extension_outbox(kind,name,payload_json,created_at,acknowledged) VALUES (?,?,?,?,?)", [
                ("message", None, json.dumps("synthetic acknowledged"), NOW, 1),
                ("message", None, json.dumps("synthetic pending"), NOW, 0),
            ])
            db.execute("INSERT INTO event_queue VALUES (?,?,?,?,?)",
                       ("legacy-event", json.dumps({"message": "synthetic"}), NOW, 1, "unknown"))
    except BaseException:
        # Only delete the path exclusively created by this invocation.
        path.unlink(missing_ok=True)
        raise


def snapshot(path):
    """Read-only logical baseline: use before migration, not as an assumed v2 schema."""
    uri = Path(path).resolve().as_uri() + "?mode=ro"
    with closing(sqlite3.connect(uri, uri=True)) as db:
        return {
            "batches": db.execute("SELECT id,body FROM workflow_batches ORDER BY id").fetchall(),
            "chats": db.execute("SELECT * FROM workflow_desktop_chats ORDER BY batch_id,agent_id").fetchall(),
            "readiness": db.execute("SELECT * FROM workflow_repository_ready ORDER BY batch_id").fetchall(),
            "inbox": db.execute("SELECT * FROM extension_inbox ORDER BY id").fetchall(),
            "outbox": db.execute("SELECT * FROM extension_outbox ORDER BY id").fetchall(),
            "events": db.execute("SELECT * FROM event_queue ORDER BY event_id").fetchall(),
            "messages": db.execute("SELECT * FROM messages ORDER BY id").fetchall(),
            "legacy_auth": db.execute("SELECT * FROM extension_auth ORDER BY id").fetchall(),
            "legacy_registrations": db.execute("SELECT * FROM extension_registrations ORDER BY installation_id").fetchall(),
        }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("path", type=Path, help="New disposable SQLite file (must not exist)")
    args = parser.parse_args()
    seed(args.path)
    print(json.dumps({k: len(v) for k, v in snapshot(args.path).items()}, sort_keys=True))


if __name__ == "__main__":
    main()

from contextlib import closing
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile

import workflow

REPOSITORY = "tammamalbony/AgentSyncTest"
REMOTE = f"https://github.com/{REPOSITORY}.git"


def git(directory, *args):
    try:
        result = subprocess.run(["git", "-C", directory, *args], capture_output=True,
                                timeout=12, env={**os.environ, "GIT_TERMINAL_PROMPT": "0", "GCM_INTERACTIVE": "Never"})
    except (OSError, subprocess.TimeoutExpired) as error:
        raise ValueError("Git could not access AgentSyncTest. Check Git and GitHub credentials on the server host.") from error
    if result.returncode:
        raise ValueError("Git could not read AgentSyncTest. Check access and the required branch on GitHub.")
    return result.stdout.decode("utf-8").replace("\r\n", "\n")


def names(run):
    if not isinstance(run, str) or not re.fullmatch(r"[a-f0-9]{32}", run):
        raise ValueError("Invalid test run ID.")
    return f"agentsync-test/{run}", f"AgentSyncTest {run} A0"


def start(path, run):
    branch, title = names(run)
    with closing(workflow.connect(path)) as db:
        existing = db.execute("SELECT 1 FROM workflow_batches WHERE id=?", (run,)).fetchone()
    if existing:
        return status(path, run)
    with tempfile.TemporaryDirectory(prefix="agentsync-repo-check-") as directory:
        git(directory, "init", "--quiet", "--bare")
        git(directory, "fetch", "--quiet", "--depth=1", REMOTE, "refs/heads/main")
        baseline = git(directory, "rev-parse", "FETCH_HEAD").strip()
        if git(directory, "show", "FETCH_HEAD:.agentsync/smoke-version").strip() != "1":
            raise ValueError("AgentSyncTest main does not have the supported setup marker.")
        git(directory, "cat-file", "-e", "FETCH_HEAD:AGENTS.md")
    prompt = (
        f"Run this one-task integration check in https://github.com/{REPOSITORY}. "
        f"Fetch main and create the exact new branch {branch} from commit {baseline}. "
        f"Add only status.txt with the exact line AgentSync pass {run} followed by a newline. "
        "Commit and push only that test branch. Leave main unchanged and do not merge. "
        "Report the pushed commit SHA. If access is unavailable, report the blocker and stop."
    )
    markdown = (
        f"---\nrepository: {REPOSITORY}\nbaseBranch: main\nreasoningEffort: high\n"
        "agentsPerTeam: 5\nmaxConcurrentTeams: 1\nexecutionMode: event-driven\nautoMerge: false\n"
        f"---\n\n# Feature 001 — AgentSync integration check\n\n{prompt}\n"
    )
    workflow.import_batch(path, {
        "batch_id": run, "files": [{"name": "agentsync-test.md", "content": markdown}],
        "tasks": [{"id": "smoke-1", "prompt": prompt}], "desktop_chats": {"A0": title},
    })
    return status(path, run)


def status(path, run, *, verify=False):
    branch, title = names(run)
    with closing(workflow.connect(path)) as db:
        row = db.execute("SELECT body FROM workflow_batches WHERE id=?", (run,)).fetchone()
    if not row:
        raise ValueError("This run has not been queued.")
    batch = json.loads(row["body"])
    if batch["desktop_chats"] != {"A0": title} or batch["tasks"][0]["id"] != "smoke-1":
        raise ValueError("Batch is not an AgentSync integration test.")
    prompt = batch["tasks"][0]["prompt"]
    baseline = re.search(r"from commit ([a-f0-9]{40})[.]", prompt)
    if baseline is None:
        raise ValueError("The test batch has no verified baseline.")
    baseline = baseline[1]
    result = workflow.a0_task(path, title)
    report = {
        "batch_id": run, "title": title, "branch": branch, "baseline": baseline,
        "state": result["state"], "markdown": batch["files"][0]["content"],
    }
    if not verify:
        return report
    if result["state"] != "task_available":
        return {**report, "detail": "Finish Desktop initialization and A0 repository confirmation before verifying output."}
    remote_ref = f"refs/heads/{branch}"
    with tempfile.TemporaryDirectory(prefix="agentsync-result-check-") as directory:
        if not git(directory, "ls-remote", "--refs", REMOTE, remote_ref).strip():
            return {**report, "verification": "waiting", "detail": "No commit has been pushed to the exact test branch yet."}
        git(directory, "init", "--quiet", "--bare")
        git(directory, "fetch", "--quiet", "--depth=2", REMOTE, remote_ref)
        tip = git(directory, "rev-parse", "FETCH_HEAD").strip()
        ancestry = git(directory, "rev-list", "--parents", "-n", "1", tip).split()
        if ancestry != [tip, baseline]:
            return {**report, "verification": "failed", "detail": "Expected exactly one new commit whose only parent is the verified baseline."}
        changes = git(directory, "diff-tree", "--no-commit-id", "--name-status", "-r", baseline, tip).strip()
        file_mode = git(directory, "ls-tree", tip, "--", "status.txt")
        if changes != "A\tstatus.txt" or not file_mode.startswith("100644 blob "):
            return {**report, "verification": "failed", "detail": "Expected one commit from the verified baseline adding only status.txt."}
        if git(directory, "show", "FETCH_HEAD:status.txt") != f"AgentSync pass {run}\n":
            return {**report, "verification": "failed", "detail": "The pushed status.txt does not contain this run's expected result."}
        return {**report, "state": "verified", "commit": tip,
                "detail": "Verified the pushed commit, its baseline, and the exact status.txt contents."}

import {useEffect, useState} from 'react';
import {browser} from 'wxt/browser';
import {localMcpTokenKey} from '../../src/local-mcp-client';

const runKey = 'agentsync.repository-test.run.v1';
const repo = 'https://github.com/tammamalbony/AgentSyncTest';
type Run = {batch_id: string; title: string; branch: string; baseline: string;
  state: 'awaiting_desktop_initialization' | 'awaiting_repository_confirmation' | 'task_available' | 'verified';
  markdown: string; detail?: string; commit?: string};

async function request(action: 'start' | 'status' | 'verify', run: string): Promise<Run> {
  const stored = await browser.storage.local.get(localMcpTokenKey);
  const token = stored[localMcpTokenKey];
  if (typeof token !== 'string' || !token) throw new Error('Pair this Chrome extension with AgentSync first.');
  const response = await fetch('http://127.0.0.1:8765/api/extension/workflow/repository-test', {
    method: 'POST',
    headers: {Authorization: 'Bearer ' + token, 'Content-Type': 'application/json'},
    body: JSON.stringify({action, run}),
    signal: AbortSignal.timeout(45000),
  });
  const result = await response.json();
  if (!response.ok) throw new Error(result.error || 'AgentSync server declined the repository test.');
  if (result.batch_id !== run) throw new Error('The server returned a different test run.');
  return result;
}

export default function RepositoryTestPanel({disabled}: {disabled: boolean}) {
  const [id, setId] = useState<string>();
  const [run, setRun] = useState<Run>();
  const [loaded, setLoaded] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  useEffect(() => {
    let active = true;
    void browser.storage.local.get(runKey).then(result => {
      if (active && typeof result[runKey] === 'string') setId(result[runKey]);
    }).catch(() => { if (active) setError('Could not open saved test status.'); })
      .finally(() => { if (active) setLoaded(true); });
    return () => { active = false; };
  }, []);

  useEffect(() => {
    if (!id || busy || run?.state === 'verified') return;
    let active = true;
    let pending = false;
    const refresh = async () => {
      if (pending) return;
      pending = true;
      try {
        const status = await request('status', id);
        if (active) setRun(previous => previous?.state === 'verified' ? previous :
          {...status, detail: previous?.state === status.state ? previous.detail : status.detail});
      } catch {
        // The first upload may still be pending. Explicit actions show the server error.
      } finally { pending = false; }
    };
    void refresh();
    const timer = window.setInterval(() => { void refresh(); }, 4000);
    return () => { active = false; window.clearInterval(timer); };
  }, [id, busy, run?.state]);

  async function act(action: 'start' | 'verify', fresh = false) {
    setBusy(true);
    setError('');
    try {
      const runId = !fresh && id ? id : crypto.randomUUID().replaceAll('-', '');
      if (runId !== id) {
        await browser.storage.local.set({[runKey]: runId});
        setId(runId);
        setRun(undefined);
      }
      setRun(await request(action, runId));
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
    } finally {
      setBusy(false);
    }
  }

  return <section className="panel" aria-label="Real repository test">
    <h2>Real repository test</h2>
    <p>Use <a href={repo} target="_blank" rel="noreferrer">AgentSyncTest</a> to generate one task from the verified baseline. The server queues A0 for Desktop. The test writes to its own branch.</p>
    <div className="buttons">
      {(!run || run.state === 'verified') && <button disabled={!loaded || busy || disabled}
        onClick={() => void act('start', run?.state === 'verified')}>
        {busy ? 'Checking…' : !run && id ? 'Retry test start' : 'Start repository test'}
      </button>}
      {run && run.state !== 'verified' && <button disabled={busy || disabled} onClick={() => void act('verify')}>Verify pushed result</button>}
    </div>
    {error && <p role="alert" className="error">{error}</p>}
    {run && <>
      <p role="status">{run.detail ?? ({
        awaiting_desktop_initialization: 'Queued. Open Chat queue in AgentSync Desktop, then refresh and initialize the named A0 chat.',
        awaiting_repository_confirmation: 'Desktop initialized A0. In that chat, use the MCP instructions from Desktop to confirm the repository and run the task.',
        task_available: 'A0 can now read the task. After the test branch is pushed, select Verify pushed result.',
        verified: 'The pushed branch and file passed verification.',
      })[run.state]}</p>
      <p><strong>A0 chat:</strong> {run.title}<br/><strong>Test branch:</strong> <code>{run.branch}</code><br/>
        <strong>Baseline:</strong> <code>{run.baseline}</code></p>
      {run.commit && <p><a href={repo + '/commit/' + run.commit} target="_blank" rel="noreferrer">Verified commit {run.commit.slice(0, 12)}</a></p>}
      <details><summary>Generated task list</summary><pre>{run.markdown}</pre></details>
    </>}
  </section>;
}

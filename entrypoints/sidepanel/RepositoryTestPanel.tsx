import {useEffect, useRef, useState} from 'react';
import {browser} from 'wxt/browser';
import {localMcpTokenKey} from '../../src/local-mcp-client';

const runKey = 'agentsync.repository-test.run.v1';
const repo = 'https://github.com/tammamalbony/AgentSyncTest';

type Run = {
  batch_id: string;
  title: string;
  branch: string;
  baseline: string;
  state: 'awaiting_desktop_initialization' | 'awaiting_repository_confirmation' | 'task_available' | 'verified';
  markdown: string;
  detail?: string;
  commit?: string;
  verification?: 'waiting' | 'failed';
};

type Step = {
  title: string;
  icon: string;
  detection: string;
  validation: string;
  confirmation: string;
};

const steps: Step[] = [
  {
    title: 'Generate the TODO',
    icon: '▤',
    detection: 'Connect to the paired local server and read AgentSyncTest main.',
    validation: 'Check the repository setup marker and AGENTS.md, then record the exact base commit.',
    confirmation: 'Queue the generated Markdown task and its run-specific A0 chat.',
  },
  {
    title: 'Initialize A0 in Desktop',
    icon: '▣',
    detection: 'Find the pending A0 chat in the Desktop Chat queue.',
    validation: 'Check the exact chat title and the AGENTSYNC READY A0 reply.',
    confirmation: 'Record initialization in Desktop.',
  },
  {
    title: 'Release the task through MCP',
    icon: '⇄',
    detection: 'A0 reads the task state using its registered chat name.',
    validation: 'A0 checks access to AgentSyncTest and its main branch.',
    confirmation: 'MCP records repository readiness and makes the task available.',
  },
  {
    title: 'Verify the pushed result',
    icon: '◆',
    detection: 'Look for the exact test branch on GitHub.',
    validation: 'Check for one commit from the recorded baseline adding only status.txt with the exact run text.',
    confirmation: 'Show the verified commit and finish the run.',
  },
];

const completedFor = {
  awaiting_desktop_initialization: 1,
  awaiting_repository_confirmation: 2,
  task_available: 3,
  verified: steps.length,
};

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
  if (result.batch_id !== run || !Object.hasOwn(completedFor, result.state)) {
    throw new Error('The server returned an unexpected test run or state.');
  }
  return result;
}

function nextAction(run: Run | undefined, starting: boolean): string {
  if (!run) return starting ? 'Checking the local server, Desktop, MCP, and repository.' : 'Start the test to generate a TODO from the repository baseline.';
  if (run.state === 'awaiting_desktop_initialization') {
    return 'In AgentSync Desktop, open Chat queue, initialize the exact A0 chat shown here, then select Record initialization.';
  }
  if (run.state === 'awaiting_repository_confirmation') {
    return 'In the initialized A0 chat, send the A0 test instructions from Desktop so MCP can confirm repository access and release the task.';
  }
  if (run.state === 'task_available') {
    return run.detail ?? 'A0 has the task. This wizard checks GitHub automatically for the pushed test branch.';
  }
  return run.detail ?? 'GitHub confirmed the expected commit and file.';
}

export default function RepositoryTestPanel({disabled}: {disabled: boolean}) {
  const [id, setId] = useState<string>();
  const [run, setRun] = useState<Run>();
  const [loaded, setLoaded] = useState(false);
  const [starting, setStarting] = useState(false);
  const [startFailed, setStartFailed] = useState(false);
  const [checking, setChecking] = useState(false);
  const [error, setError] = useState('');
  const [checkedAt, setCheckedAt] = useState<Date>();
  const [refreshKey, setRefreshKey] = useState(0);
  const actionInProgress = useRef(false);
  const reportEvents = useRef<{at: string; detail: string}[]>([]);
  const [copyStatus, setCopyStatus] = useState('');
  const phase = run?.state;
  const verification = run?.verification;
  const completed = phase ? completedFor[phase] : 0;

  function record(detail: string) {
    const events = reportEvents.current;
    if (events.at(-1)?.detail === detail) return;
    events.push({at: new Date().toISOString(), detail});
    if (events.length > 100) events.shift();
  }

  useEffect(() => {
    let active = true;
    void browser.storage.local.get(runKey).then(result => {
      if (active && typeof result[runKey] === 'string') setId(result[runKey]);
    }).catch(() => { if (active) setError('Could not open saved test status.'); })
      .finally(() => { if (active) setLoaded(true); });
    return () => { active = false; };
  }, []);

  useEffect(() => {
    if (!id || starting || startFailed || phase === 'verified') return;
    let active = true;
    let timer: number | undefined;
    const refresh = async () => {
      setChecking(true);
      try {
        const status = await request(phase === 'task_available' ? 'verify' : 'status', id);
        if (!active) return;
        setRun(status);
        record(`Server state ${status.state}${status.detail ? ' — ' + status.detail : ''}`);
        setCheckedAt(new Date());
        setError('');
        if (status.state === 'verified' || status.verification === 'failed') return;
      } catch (reason) {
        if (!active) return;
        const message = reason instanceof Error ? reason.message : String(reason);
        record(`Status check failed — ${message}`);
        setError(message);
        if (!phase || verification === 'failed') return;
      } finally {
        if (active) setChecking(false);
      }
      timer = window.setTimeout(() => void refresh(), phase === 'task_available' ? 15000 : 4000);
    };
    void refresh();
    return () => { active = false; window.clearTimeout(timer); };
  }, [id, starting, startFailed, phase, verification, refreshKey]);

  async function start() {
    if (actionInProgress.current) return;
    actionInProgress.current = true;
    setStarting(true);
    setStartFailed(false);
    setChecking(false);
    setError('');
    try {
      const runId = !id || phase === 'verified' ? crypto.randomUUID().replaceAll('-', '') : id;
      if (runId !== id) {
        await browser.storage.local.set({[runKey]: runId});
        setId(runId);
        setRun(undefined);
        setCheckedAt(undefined);
        reportEvents.current = [];
        setCopyStatus('');
      }
      record('Started repository test.');
      const started = await request('start', runId);
      record(`Server state ${started.state}`);
      setRun(started);
      setCheckedAt(new Date());
    } catch (reason) {
      const message = reason instanceof Error ? reason.message : String(reason);
      record(`Start failed — ${message}`);
      setStartFailed(true);
      setError(message);
    } finally {
      actionInProgress.current = false;
      setStarting(false);
    }
  }

  async function copyReport() {
    const lines = [
      'AgentSync | Live repository test',
      `Report generated: ${new Date().toISOString()}`,
      `Repository: ${repo}`,
      `Run ID: ${id ?? 'Not assigned'}`,
      `Progress: ${completed} of ${steps.length} steps confirmed`,
      `Server state: ${phase ?? (starting ? 'Starting' : startFailed ? 'Start failed' : 'Waiting to start')}`,
      `Last successful check: ${checkedAt?.toISOString() ?? 'None'}`,
      `Current action: ${nextAction(run, starting)}`,
      ...(error ? [`Error: ${error}`] : []),
      ...(run ? [`A0 chat: ${run.title}`, `Branch: ${run.branch}`, `Baseline: ${run.baseline}`] : []),
      ...(run?.commit ? [`Verified commit: ${repo}/commit/${run.commit}`] : []),
      '',
      'Steps and evidence',
      ...steps.flatMap((step, index) => [
        `${index + 1}. ${step.title} · ${stepState(index)}`,
        `Detection: ${step.detection}`,
        `Validation: ${step.validation}`,
        `Confirmation: ${step.confirmation}`,
        '',
      ]),
      'Recent events from this panel session',
      ...reportEvents.current.map(event => `[${event.at}] ${event.detail}`),
      ...(run ? ['', 'Generated TODO', run.markdown] : []),
    ];
    try {
      if (!await browser.permissions.request({permissions: ['clipboardWrite']})) {
        throw new Error('Clipboard permission was not granted.');
      }
      await navigator.clipboard.writeText(lines.join('\n'));
      setCopyStatus('Test report copied.');
    } catch (reason) {
      setCopyStatus(reason instanceof Error ? reason.message : String(reason));
    }
  }

  function stepState(index: number): string {
    if (index < completed) return 'Confirmed';
    if (index > completed) return 'Pending';
    return verification === 'failed' ? 'Failed' : 'Current';
  }

  return <section className="panel repository-wizard" aria-label="Live repository test">
    <header className="repository-wizard-header">
      <div><h2>Live repository test</h2><a href={repo} target="_blank" rel="noreferrer">AgentSyncTest ↗</a></div>
      <strong>{completed} / {steps.length}</strong>
    </header>
    <progress aria-label="Repository test progress" value={completed} max={steps.length}/>
    <div className="repository-wizard-status" role="status">
      <strong>{phase === 'verified' ? 'Verified on GitHub' : verification === 'failed' ? 'Result failed validation' :
        starting ? 'Starting' : startFailed ? 'Start failed' : phase === 'task_available' ? 'Watching GitHub' : phase ? 'Action needed' : 'Ready to start'}</strong>
      <span>{nextAction(run, starting)}</span>
      {checkedAt && <small>Last checked {checkedAt.toLocaleTimeString()}</small>}
    </div>
    <div className="buttons">
      {(!run || phase === 'verified') && <button disabled={!loaded || starting || checking || disabled}
        onClick={() => void start()}>
        {starting ? 'Starting…' : phase === 'verified' ? 'Start new test' : id ? 'Retry test start' : 'Start live test'}
      </button>}
      <button type="button" className="secondary-button" disabled={!loaded || (!id && !error)}
        onClick={() => void copyReport()}>Copy report</button>
      {run && phase !== 'verified' && <button disabled={checking || disabled}
        onClick={() => setRefreshKey(value => value + 1)}>{checking ? 'Checking…' : 'Check now'}</button>}
    </div>
    {copyStatus && <p role="status">{copyStatus}</p>}
    {error && <p role="alert" className="error">{error}</p>}
    <ol className="repository-wizard-steps">
      {steps.map((step, index) => {
        const done = index < completed;
        const current = index === completed;
        const state = stepState(index);
        return <li key={step.title} data-state={state} aria-current={current ? 'step' : undefined}>
          <details open={current || undefined}>
            <summary><span className="repository-step-icon" aria-hidden="true">{done ? '✓' : step.icon}</span>
              <span>{step.title}<small>{state}</small></span></summary>
            <dl>
              <dt>Detection</dt><dd>{step.detection}</dd>
              <dt>Validation</dt><dd>{step.validation}</dd>
              <dt>Confirmation</dt><dd>{step.confirmation}</dd>
            </dl>
          </details>
        </li>;
      })}
    </ol>
    {run && <div className="repository-wizard-evidence">
      <dl>
        <dt>A0 chat</dt><dd>{run.title}</dd>
        <dt>Test branch</dt><dd><code>{run.branch}</code></dd>
        <dt>Baseline</dt><dd><code>{run.baseline}</code></dd>
      </dl>
      {run.commit && <p><a href={repo + '/commit/' + run.commit} target="_blank" rel="noreferrer">Verified commit {run.commit.slice(0, 12)} ↗</a></p>}
      <details><summary>Generated TODO</summary><pre>{run.markdown}</pre></details>
    </div>}
  </section>;
}

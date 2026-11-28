import {useState} from 'react';

const endpoint = 'http://127.0.0.1:8765';
type Health = {name: string; nonce: string; paired: boolean; desktop_last_seen?: string; mcp_last_seen?: string; extension_heartbeat_at?: string};
type Step = {label: string; state: 'Passed' | 'Failed' | 'Unverified' | 'Skipped'; detail: string};

async function get(path: string, token?: string): Promise<unknown> {
  const response = await fetch(endpoint + path, {
    cache: 'no-store',
    signal: AbortSignal.timeout(4500),
    headers: token ? {Authorization: 'Bearer ' + token} : undefined,
  });
  if (!response.ok) throw new Error('HTTP ' + response.status);
  return response.json();
}

function heartbeat(label: string, lastSeen: string | undefined, recovery: string, seconds = 15): Step {
  const age = Date.now() - Date.parse(lastSeen ?? '');
  return age >= -1000 && age < seconds * 1000
    ? {label, state: 'Passed', detail: 'Heartbeat observed in the last ' + seconds + ' seconds.'}
    : {label, state: 'Unverified', detail: recovery};
}

export default function LocalMcpDiagnostics({getToken, disabled}: {getToken: () => Promise<string | undefined>; disabled: boolean}) {
  const [checking, setChecking] = useState(false);
  const [report, setReport] = useState<{time: string; steps: Step[]}>();
  const [copyMessage, setCopyMessage] = useState('');

  async function run() {
    setChecking(true);
    setCopyMessage('');
    const time = new Date().toLocaleString();
    const steps: Step[] = [];
    try {
      let health: Health;
      try {
        const nonce = crypto.randomUUID().replaceAll('-', '');
        health = await get('/api/diagnostics/status?nonce=' + nonce) as Health;
        if (health?.name !== 'AgentSync Desktop MCP' || health.nonce !== nonce)
          throw new Error('The server name or request ID did not match.');
        steps.push({label: 'Local server', state: 'Passed', detail: 'AgentSync Desktop MCP returned the matching request ID at ' + endpoint + '.'});
      } catch (error) {
        const reason = error instanceof Error ? error.message : String(error);
        const recovery = reason === 'HTTP 404'
          ? 'Update AgentSync Desktop and restart its local server.'
          : 'Open AgentSync Desktop → Server and check that the local server is running on port 8765.';
        steps.push({label: 'Local server', state: 'Failed', detail: reason + ' ' + recovery});
        for (const label of ['AgentSync Desktop', 'MCP process', 'Extension heartbeat', 'Extension pairing and reply'])
          steps.push({label, state: 'Skipped', detail: 'The local server could not be verified.'});
        return;
      }

      steps.push(
        heartbeat('AgentSync Desktop', health.desktop_last_seen, 'Open the updated AgentSync Desktop app and wait for its heartbeat.'),
        heartbeat('MCP process', health.mcp_last_seen, 'Start AgentSync Desktop MCP from your MCP client.'),
        heartbeat('Extension heartbeat', health.extension_heartbeat_at, 'Reload the updated extension, check its pairing, and allow up to one minute for Chrome to send a heartbeat.', 90),
      );
      const label = 'Extension pairing and reply';
      try {
        const token = await getToken();
        if (!token) throw new Error(health.paired ? 'This extension copy has no saved pairing.' : 'The extension is not paired.');
        const reply = await get('/api/extension/outbox', token) as {items?: unknown};
        if (!Array.isArray(reply?.items)) throw new Error('The server returned an invalid authenticated reply.');
        steps.push({label, state: 'Passed', detail: 'The server accepted this extension token and returned an authenticated reply.'});
      } catch (error) {
        const reason = error instanceof Error ? error.message : String(error);
        const recovery = reason === 'HTTP 401' || !health.paired || reason.includes('pairing')
          ? 'Get a new code in AgentSync Desktop → Server → Connections and pair this copy.'
          : 'Check the local server and run the test again.';
        steps.push({label, state: 'Failed', detail: reason + ' ' + recovery});
      }
    } finally {
      setReport({time, steps});
      setChecking(false);
    }
  }

  async function copy() {
    if (!report) return;
    const lines = report.steps.map(({label, state, detail}, index) => [index + 1, label, state, detail].join(' · '));
    try {
      await navigator.clipboard.writeText(['AgentSync connection report', report.time, ...lines].join('\n'));
      setCopyMessage('Report copied.');
    } catch {
      setCopyMessage('Clipboard unavailable. Select the report text to copy it.');
    }
  }

  return <section className="local-mcp-diagnostics" aria-label="Connection test">
    <h3>Connection test</h3>
    <div className="buttons">
      <button type="button" disabled={disabled || checking} onClick={() => void run()}>{checking ? 'Testing…' : 'Run connection test'}</button>
      {report && <button type="button" className="secondary-button" onClick={() => void copy()}>Copy report</button>}
    </div>
    {report && <div aria-live="polite">
      <small>Checked {report.time}</small>
      <ol className="local-mcp-checks">
        {report.steps.map(({label, state, detail}) => <li key={label}>
          <i className="local-mcp-check-dot" data-outcome={state} aria-hidden="true"/>
          <div><strong>{label} · {state}</strong><p>{detail}</p></div>
        </li>)}
      </ol>
    </div>}
    {copyMessage && <small role="status">{copyMessage}</small>}
  </section>;
}

export default function GuideTab(){
  const open=(hash:string)=>window.open(`http://127.0.0.1:8765/${hash}`,'_blank','noopener,noreferrer');
  return <section className="guide-page" aria-labelledby="guide-title">
    <header className="guide-header">
      <p className="eyebrow">AGENTSYNC SERVER</p>
      <h2 id="guide-title">Manage workflows on the server</h2>
      <p>The local server owns workflow state, decisions, command scheduling, and recovery. This extension carries out the chat actions the server assigns and reports observations and responses.</p>
      <div className="buttons">
        <button type="button" onClick={()=>open('#workflow-test')}>Create a workflow</button>
        <button type="button" onClick={()=>open('#workflows')}>Manage workflows</button>
      </div>
    </header>
    <section className="panel guide-panel" aria-labelledby="guide-tools-title">
      <div className="guide-section-heading"><span className="guide-kicker">CLIENT TOOLS</span><h3 id="guide-tools-title">What Chrome reports</h3></div>
      <ul>
        <li>ChatGPT detector and composer state</li>
        <li>Server-assigned chat actions and stable responses</li>
        <li>Authorized conversation cleanup results</li>
      </ul>
      <p className="guide-note">Workflow controls and recovery are available from the local server dashboard. The extension does not monitor A0 chats for unscheduled decisions.</p>
    </section>
  </section>;
}

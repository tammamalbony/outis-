import {useEffect,useState} from 'react';
import {browser} from 'wxt/browser';
import type {CachedWorkflowViews,TodoContext} from '../../src/v2-workflow-client';
type Reply={error?:string;reportId?:string;recovery?:string;draftReady?:boolean;identity?:{clientId:string};receipts?:{workflowId:string;duplicate:boolean}[];views?:CachedWorkflowViews};
async function rpc(message:Record<string,unknown>):Promise<Reply>{
  const value=await browser.runtime.sendMessage(message) as Reply|undefined;
  if(!value)throw new Error('No background response.');
  return value;
}
export default function V2WorkflowPanel(){
  const [files,setFiles]=useState<File[]>([]),[profile,setProfile]=useState(''),[repo,setRepo]=useState(''),[branch,setBranch]=useState('main');
  const [instructions,setInstructions]=useState(''),[requirements,setRequirements]=useState(''),[preferences,setPreferences]=useState(''),[permissions,setPermissions]=useState('');
  const [merge,setMerge]=useState<TodoContext['mergePolicy']>('NEVER'),[cleanup,setCleanup]=useState<TodoContext['cleanupPolicy']>('DELETE_AFTER_CLOSEOUT');
  const [syncError,setSyncError]=useState('');
  const [reports,setReports]=useState<Record<string,string>>({});
  const [views,setViews]=useState<CachedWorkflowViews>(),[busy,setBusy]=useState(false),[error,setError]=useState(''),[notice,setNotice]=useState('');
  const lines=(value:string)=>value.split(/\r?\n/).map(line=>line.trim()).filter(Boolean);
  async function run(action:()=>Promise<void>){
    setBusy(true);setError('');setNotice('');
    try{await action();}catch(e){setError(e instanceof Error?e.message:'Operation failed.');}finally{setBusy(false);}
  }
  async function refresh(){
    const response=await rpc({type:'AGENTSYNC_V2_STATUS'});
    setViews(response.views);
    if(response.error)throw new Error(response.error+' Cached data, if displayed, is not current.');
  }
  useEffect(()=>{
    let active=true;
    const poll=async()=>{
      try{
        const result=await rpc({type:'AGENTSYNC_V2_STATUS'});
        if(active){setViews(result.views);setSyncError(result.error??'');}
      }catch{if(active)setSyncError('Could not refresh server status.');}
    };
    void poll();
    const timer=window.setInterval(()=>void poll(),10000);
    return ()=>{active=false;window.clearInterval(timer);};
  },[]);
  async function recover(workflowId:string,conversationId:string,draft:boolean){
    const reply=await rpc({type:'AGENTSYNC_V2_RECOVERY',workflowId,conversationId,draft});
    if(reply.error)throw new Error(reply.error);
    if(draft&&reply.draftReady){setNotice('Recovery draft opened in ChatGPT.');return;}
    if(!reply.recovery)throw new Error('No recovery records available.');
    await navigator.clipboard.writeText(reply.recovery);
    setNotice('Recovery context copied.');
  }
  return <section className="panel" role="tabpanel" id="panel-v2" aria-labelledby="tab-v2">
    <h2>AgentSync 2 · server workflows</h2>
    <p>Pair this Chrome installation in Local MCP, then submit a TODO file for each workflow.</p>
    <div className="buttons"><button disabled={busy} onClick={()=>void run(refresh)}>Refresh status</button></div>
    <h2>Upload TODO files</h2>
    <label>Chrome profile name<input value={profile} maxLength={120} onChange={e=>setProfile(e.target.value)} disabled={busy}/></label>
    <label>Repository (owner/name)<input value={repo} onChange={e=>setRepo(e.target.value)} disabled={busy}/></label>
    <label>Base branch<input value={branch} onChange={e=>setBranch(e.target.value)} disabled={busy}/></label>
    <label>Instructions<textarea value={instructions} onChange={e=>setInstructions(e.target.value)} disabled={busy}/></label>
    <label>Requirements (one per line)<textarea value={requirements} onChange={e=>setRequirements(e.target.value)} disabled={busy}/></label>
    <label>Preferences (one per line)<textarea value={preferences} onChange={e=>setPreferences(e.target.value)} disabled={busy}/></label>
    <label>Permissions / constraints (one per line)<textarea value={permissions} onChange={e=>setPermissions(e.target.value)} disabled={busy}/></label>
    <label>Merge policy<select value={merge} onChange={e=>setMerge(e.target.value as TodoContext['mergePolicy'])} disabled={busy}><option value="NEVER">Never merge</option><option value="EXPLICIT_APPROVAL">Explicit approval required</option></select></label>
    <label>Cleanup policy<select value={cleanup} onChange={e=>setCleanup(e.target.value as TodoContext['cleanupPolicy'])} disabled={busy}><option value="DELETE_AFTER_CLOSEOUT">Delete task chats and archive coordinator</option><option value="RETAIN">Retain conversations</option><option value="ARCHIVE_AFTER_CLOSEOUT">Archive after verified closeout</option></select></label>
    <label>Choose raw TODO files<input type="file" multiple accept=".md,.markdown,.txt,text/plain,text/markdown" disabled={busy} onChange={e=>{setFiles(Array.from(e.currentTarget.files??[]));e.currentTarget.value='';}}/></label>
    <p>{files.map(f=>f.name).join(', ')||'No files selected'}</p>
    <button disabled={busy||!files.length||!profile.trim()||!repo.trim()||!branch.trim()} onClick={()=>void run(async()=>{
      const context:TodoContext={repository:repo.trim(),chromeProfile:profile.trim(),baseBranch:branch.trim(),instructions,requirements:lines(requirements),preferences:lines(preferences),permissions:lines(permissions),mergePolicy:merge,cleanupPolicy:cleanup};
      const response=await rpc({type:'AGENTSYNC_V2_UPLOAD',context,files:await Promise.all(files.map(async f=>({name:f.name,content:await f.text()})))});
      if(response.error||!response.receipts||response.receipts.length!==files.length)throw new Error(response.error||'Not all uploads acknowledged; retry identical files/context.');
      setNotice('Server acknowledged '+response.receipts.length+' workflow(s).');setFiles([]);await refresh();
    })}>Upload to server</button>
    {error&&<p role="alert" className="error">{error}</p>}{notice&&<p role="status" className="notice">{notice}</p>}
    <h2>Server workflow state</h2>
    {syncError&&<p role="status">Sync paused or unavailable. Status may be stale. {syncError}</p>}
    {views?<><p>Last observed: {new Date(views.observedAt).toLocaleString()} · Client {views.clientId}</p>
      {!views.workflows.length&&<p>No server workflows returned.</p>}
      {views.workflows.map(w=><div className="local-mcp-item" key={w.workflowId}><strong>{w.name}</strong><p>{w.state} · v{w.stateVersion}{w.progressPercent===undefined?'':' · '+w.progressPercent+'%'}</p><small>{w.workflowId}</small>
        <p>{w.taskCount===undefined||w.completedTaskCount===undefined?'Task counts not supplied by server':w.completedTaskCount+' / '+w.taskCount+' tasks complete'}</p>
        {w.a0Handoff&&<p>The paired profile starts A0 automatically when ChatGPT access is available.</p>}
        {w.a0Handoff&&<div>
          <label>A0 report JSON<textarea value={reports[w.workflowId]??''}
            onChange={e=>setReports({...reports,[w.workflowId]:e.target.value})} disabled={busy}/></label>
          <button disabled={busy||!reports[w.workflowId]?.trim()} onClick={()=>void run(async()=>{
            const reply=await rpc({type:'AGENTSYNC_V2_A0_REPORT',workflowId:w.workflowId,packet:reports[w.workflowId]});
            if(reply.error||!reply.reportId)throw new Error(reply.error||'A0 report was not accepted.');
            setNotice('A0 report delivered to the Desktop workflow inbox.');
            setReports({...reports,[w.workflowId]:''});
          })}>Send A0 report</button>
        </div>}
        {w.coordinatorReplies?.map(reply=><details key={reply.reportId}><summary>Coordinator reply</summary><pre>{reply.summary}</pre></details>)}
        {w.chats?.map(chat=><div className="buttons" key={chat.conversationId}>
          <span>{chat.slot}</span>
          <button disabled={busy} onClick={()=>void run(()=>recover(w.workflowId,chat.conversationId,true))}>Open recovery draft</button>
          <button disabled={busy} onClick={()=>void run(()=>recover(w.workflowId,chat.conversationId,false))}>Copy recovery</button>
        </div>)}
        {w.activeTaskId&&<p>Active task: {w.activeTaskId}</p>}
        {w.blockers===undefined?<p>Blocker details not supplied by server.</p>:w.blockers.map(b=><p key={b.messageId}>{b.question}</p>)}
      </div>)}</>:<p>Refresh to query the registered server.</p>}
  </section>;
}

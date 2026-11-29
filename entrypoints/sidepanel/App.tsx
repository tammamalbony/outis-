import {openChatRecoveryDraft} from '../../src/v2-chrome-worker';
import V2WorkflowPanel from './V2WorkflowPanel';
import {uploadDesktopWorkflow} from '../../src/local-mcp-client';
import { useCallback,useEffect,useState } from 'react';
import { liveQuery } from 'dexie';
import { db,importBatch,registerChat,replaceChat,queuePrompt,confirmOrder,markStopped,pauseBatch,pauseAllBatches,setAllBatchesPaused,cancelOrder,getPendingPrompt,getResumeBrief,authorizeChatSetupRetry } from '../../src/database';
import type {Agent,Batch,Team,Event,Order,HistoryEntry,AgentBridgeObservation} from '../../src/core';
import { activeTeamIds } from '../../src/scheduler';
import { executionPhase } from '../../src/execution';
import { chatAdapter } from '../../src/chat-adapter';
import ProtocolPanel from './ProtocolPanel';
import TeamLifecyclePanel from './TeamLifecyclePanel';
import {batchCompletion} from '../../src/team-lifecycle';
import ChatMonitor from './ChatMonitor';
import A0BridgePanel from './A0BridgePanel';
import ProgressOverview from './ProgressOverview';
import HistoryTab from './HistoryTab';
import SettingsTab from './SettingsTab';
import PermissionsTab from './PermissionsTab';
import TimingSettingsTab from './TimingSettingsTab';
import GuideTab from './GuideTab';
import GitHubTab from './GitHubTab';
import RepositoryTestPanel from './RepositoryTestPanel';
import LocalMcpPanel from './LocalMcpPanel';
import ChatGPTTestWizard from './ChatGPTTestWizard';
import StatusTab from './StatusTab';
import {clearTimingSettings} from '../../src/extension-settings';
import {clearAllRepositoryWizardData} from '../../src/repository-wizard';
const themeKey='agentsync.appearance.v1';
const errorLogKey='agentsync.error-logs.v1';
type ErrorLogEntry={createdAt:string;message:string};
function readErrorLogs():ErrorLogEntry[]{try{const value=JSON.parse(window.localStorage.getItem(errorLogKey)??'[]');return Array.isArray(value)?value.filter(item=>item&&typeof item.createdAt==='string'&&typeof item.message==='string').slice(0,100):[];}catch{return [];}}
function saveErrorLog(message:string):ErrorLogEntry[]{const next=[{createdAt:new Date().toISOString(),message},...readErrorLogs()].slice(0,100);try{window.localStorage.setItem(errorLogKey,JSON.stringify(next));}catch{/* The current error remains visible even if browser storage is full. */}return next;}
type Snapshot={batches:Batch[];teams:Team[];agents:Agent[];events:Event[];orders:Order[];history:HistoryEntry[];bridgeObservations:AgentBridgeObservation[]};
const empty:Snapshot={batches:[],teams:[],agents:[],events:[],orders:[],history:[],bridgeObservations:[]};
export default function App(){
 const [data,setData]=useState(empty),[selected,setSelected]=useState(''),[error,setError]=useState(''),[notice,setNotice]=useState(''),[busy,setBusy]=useState(false),[selectedTaskFiles,setSelectedTaskFiles]=useState<File[]>([]),[urls,setUrls]=useState<Record<string,string>>({}),[replacementUrls,setReplacementUrls]=useState<Record<string,string>>({}),[custom,setCustom]=useState<Record<string,string>>({}),[activeTab,setActiveTab]=useState<'guide'|'workspace'|'v2'|'github'|'chatgpt'|'status'|'bridge'|'history'|'permissions'|'timing'|'settings'>('guide'),[errorLogs,setErrorLogs]=useState<ErrorLogEntry[]>(readErrorLogs),[theme,setTheme]=useState<'dark'|'light'>(()=>window.localStorage.getItem(themeKey)==='light'?'light':'dark');
 useEffect(()=>{const s=liveQuery(()=>db.transaction('r',[db.batches,db.teams,db.agents,db.events,db.orders,db.history,db.bridgeObservations],async()=>({batches:await db.batches.toArray(),teams:await db.teams.toArray(),agents:await db.agents.toArray(),events:await db.events.toArray(),orders:await db.orders.toArray(),history:await db.history.toArray(),bridgeObservations:await db.bridgeObservations.toArray()}))).subscribe({next:setData,error:e=>{const message=e instanceof Error?e.message:String(e);setError(message);setErrorLogs(saveErrorLog(`Local data store: ${message}`));}});return()=>s.unsubscribe();},[]);
 const team=data.teams.find(t=>t.id===selected)??data.teams[0], batch=data.batches.find(b=>b.id===team?.batchId);
 const completion=batchCompletion(data.teams,team?.batchId??'');
 const activeCount=batch?activeTeamIds(data.teams.filter(t=>t.batchId===batch.id),data.agents,data.orders).size:0;
 const settingsLogs=[...errorLogs,...data.events.filter(item=>/ERROR|FAILED/.test(item.type)).map(item=>({createdAt:item.createdAt,message:`${item.type}${item.detail?`: ${item.detail}`:''}`,source:data.teams.find(record=>record.id===item.teamId)?.title??'Team event'}))].sort((a,b)=>b.createdAt.localeCompare(a.createdAt)).slice(0,100);
 const handlePermissionError=useCallback((message:string)=>setErrorLogs(saveErrorLog(message)),[]);
 async function run(fn:()=>Promise<unknown>,success?:string){setBusy(true);setError('');setNotice('');try{await fn();if(success)setNotice(success);}catch(e){const message=e instanceof Error?e.message:String(e);setError(message);setErrorLogs(saveErrorLog(message));}finally{setBusy(false);}}
 useEffect(()=>{
   const apply=(generation:unknown)=>{
     if(typeof generation!=='string'||window.localStorage.getItem('agentsync.reset-generation')===generation)return;
     window.localStorage.removeItem(themeKey);
     window.localStorage.removeItem(errorLogKey);
     window.localStorage.setItem('agentsync.reset-generation',generation);
     window.location.reload();
   };
   const reset=(changes:Record<string,{newValue?:unknown}>,area:string)=>{
     if(area==='local')apply(changes['agentsync.reset-generation']?.newValue);
   };
   browser.storage.onChanged.addListener(reset);
   void browser.storage.local.get('agentsync.reset-generation').then(values=>apply(values['agentsync.reset-generation']));
   return ()=>browser.storage.onChanged.removeListener(reset);
 },[]);
 async function clearAllData(){await chatAdapter.disableA0Bridge();await chatAdapter.setPageStatusRailEnabled(false);await clearTimingSettings();await clearAllRepositoryWizardData();db.close();await db.delete();window.localStorage.removeItem(themeKey);window.localStorage.removeItem(errorLogKey);window.location.reload();}
 return <main data-theme={theme}><header className="brand-header"><div className="brand-lockup"><img src="/agentsync-icons/agentsync-128.png" alt=""/><div><p className="eyebrow">DEVELOPMENT CONTROL PLANE</p><h1>AgentSync <span>0.2</span></h1><p>Coordinate every chat. See work move.</p></div></div><button className="theme-toggle" type="button" aria-label={`Switch to ${theme==='dark'?'light':'dark'} theme`} onClick={()=>setTheme(current=>{const next=current==='dark'?'light':'dark';window.localStorage.setItem(themeKey,next);return next;})}>{theme==='dark'?'☼':'◐'} <span>{theme==='dark'?'Light':'Dark'} mode</span></button></header>
 <nav className="app-tabs" role="tablist" aria-label="AgentSync sections">{([['guide','?','Quick guide'],['workspace','▦','Workspace'],['v2','⇄','AgentSync 2 workflows'],['github','◉','GitHub'],['chatgpt','✧','ChatGPT test wizard'],['status','●','Live status'],['bridge','⌘','Local MCP bridge'],['history','◷','History'],['permissions','◇','Permissions'],['timing','◴','Timing settings'],['settings','⚙','Settings']] as const).map(([id,icon,label])=><button key={id} type="button" role="tab" id={`tab-${id}`} aria-label={label} title={label} data-tooltip={label} aria-selected={activeTab===id} aria-controls={`panel-${id}`} onClick={()=>setActiveTab(id as typeof activeTab)}><span aria-hidden="true">{icon}</span></button>)}</nav>
  {activeTab==='guide'?<section role="tabpanel" id="panel-guide" aria-labelledby="tab-guide"><GuideTab onOpenWorkspace={()=>setActiveTab('workspace')} onOpenGitHub={()=>setActiveTab('github')}/></section>:activeTab==='v2'?<V2WorkflowPanel/>:activeTab==='status'?<StatusTab teams={data.teams} agents={data.agents} orders={data.orders} events={data.events} observations={data.bridgeObservations} onOpenChat={url=>void run(()=>chatAdapter.openExisting(url))}/>:activeTab==='github'?<GitHubTab batches={data.batches} teams={data.teams} agents={data.agents} events={data.events} selectedTeam={team} onSelectTeam={setSelected} onOpenWorkspace={()=>setActiveTab('workspace')}/>:activeTab==='chatgpt'?<ChatGPTTestWizard savedAgents={data.agents}/>:activeTab==='workspace'?<section role="tabpanel" id="panel-workspace" aria-labelledby="tab-workspace">
 <nav className="wizard-actions" aria-label="Workflow steps"><a href="#workflow-import"><span>1</span>Import</a><a href="#workflow-plan"><span>2</span>Approve plan</a><a href="#workflow-monitor"><span>3</span>Monitor</a><a href="#workflow-agents"><span>4</span>Work &amp; review</a></nav>
 <ProgressOverview teams={data.teams} agents={data.agents}/>
 <section className="metrics">{[['Teams',data.teams.length],['Agents',data.agents.length],['Pending prompts',data.orders.filter(o=>o.state==='PENDING').length]].map(([label,n])=><div key={label}><b>{n}</b><small>{label}</small></div>)}</section>
 <section className="panel"><h2>Execution controls</h2><p>Pause existing batches to stop new local prompt handoffs. This cannot stop generation already running in ChatGPT, revoke copied prompts, or block manually opened chats.</p><div className="buttons"><button disabled={busy||!data.batches.length} onClick={()=>void run(()=>setAllBatchesPaused(true),'Local batches paused.')}>Pause all local batches</button><button disabled={busy||!data.batches.some(batch=>batch.pauseReason==='BULK')} onClick={()=>void run(()=>setAllBatchesPaused(false),'Bulk-paused local batches resumed.')}>Resume all local batches</button><button disabled={busy||!data.batches.length} onClick={()=>{if(window.confirm('Pause every existing batch? Inspect already running chats manually.'))void run(()=>pauseAllBatches('EMERGENCY'),'Existing batches paused.');}}>Emergency pause</button><button disabled={busy||!data.batches.length} onClick={()=>{if(window.confirm('Report a ChatGPT usage limit and pause every existing batch? Resume only when permitted.'))void run(()=>pauseAllBatches('USAGE_LIMIT'),'Usage limit recorded; existing batches paused.');}}>Report usage limit</button></div></section>
 <div id="workflow-monitor"><ChatMonitor agents={data.agents} teams={data.teams} orders={data.orders} observations={data.bridgeObservations} onOpenChat={url=>void run(()=>chatAdapter.openExisting(url))}/></div>
 <A0BridgePanel teams={data.teams} agents={data.agents}/>
 <section id="workflow-import">
  <label className="import">Choose task files (.md)
   <input type="file" multiple accept=".md,.markdown,text/markdown,text/plain" disabled={busy} onChange={event=>{
     setSelectedTaskFiles(Array.from(event.currentTarget.files ?? []));
     event.currentTarget.value='';
   }}/>
  </label>
  {selectedTaskFiles.length>0&&<>
   <ol className="setting-status">{selectedTaskFiles.map((file,index)=><li key={index}>{file.name}</li>)}</ol>
   <button type="button" disabled={busy} onClick={()=>void run(async()=>{
     const result=await uploadDesktopWorkflow(selectedTaskFiles);
     setSelectedTaskFiles([]);
     setNotice(`Server accepted ${result.taskCount} task(s). A0 is queued for AgentSync Desktop as “${result.desktopChats.A0}”.`);
   })}>Upload batch for Desktop</button>
   {selectedTaskFiles.length===1&&<button type="button" disabled={busy} onClick={()=>{
     const access=chatAdapter.ensureChatAccess();
     void run(async()=>{
       if(!await access)throw new Error('ChatGPT access was not granted. The file was not imported.');
       const file=selectedTaskFiles[0];
       const batchId=await importBatch(file.name,await file.text());
       setSelectedTaskFiles([]);
       const first=await db.teams.where('batchId').equals(batchId).first();
       if(first)setSelected(first.id);
       await chatAdapter.startA0PlanningBatch(batchId);
     },'A0 finished planning. Review its reply, discuss any blockers with A0, then paste the plan here.');
   }}>Import and start A0 in Chrome</button>}
  </>}
 </section>
 {error&&<p role="alert" className="error">{error}</p>}{notice&&<p role="status" className="notice">{notice}</p>}
 {!team?<section className="panel"><h2>No feature teams yet</h2><p>Import the example tasks.md to create one supervisor and five developer records per feature.</p></section>:<>
 <section className="panel"><label>Feature team<select value={team.id} onChange={e=>setSelected(e.target.value)}>{data.teams.map(t=><option key={t.id} value={t.id}>{t.title}</option>)}</select></label><h2>{team.title}</h2><p>{team.repository} · {team.baseBranch}</p><p className="mono">{team.branch}</p><p>Reserved teams: {activeCount}/{batch?.config.maxConcurrentTeams??0}</p><p>Locally finalized: {completion.completed}/{completion.total}{completion.done?' · Batch complete locally':''}</p><p>GitHub: {team.pullRequestNumber?'PR #'+team.pullRequestNumber:'not bound'} · {team.reasoningEffort} effort requested</p><button disabled={busy||!batch} onClick={()=>{if(!batch?.paused||window.confirm('Confirm the reason for the pause is resolved and manual submissions are permitted.'))void run(()=>pauseBatch(team.batchId,!batch?.paused));}}>{batch?.paused?'Resume batch':'Pause batch'}</button>{batch?.paused&&<p className="error">Batch paused ({batch.pauseReason??'MANUAL'}): no new orders or prompt copying. Record any prompt already sent.</p>}</section>
 <div id="workflow-plan"><TeamLifecyclePanel key={team.id} team={team} agents={data.agents} orders={data.orders} events={data.events} a0Observation={data.bridgeObservations.find(item=>item.agentId===`${team.id}:A0`)} onContinueA0={()=>void run(()=>chatAdapter.continueA0Workflow(team.id),'A0 response processed. AgentSync will continue eligible work.')} externalBusy={busy}/></div>
 <h2 id="workflow-agents">Agents</h2><section className="panel"><p>Optional ChatGPT tab access enables saved-tab reuse and reading the active conversation URL. Page messages are retained in local history only while the A0 bridge is enabled and observing that chat.</p><p>Always verify the conversation and requested reasoning effort before manually sending a prompt. If a usage limit appears, pause the batch and resume only when available.</p></section>{data.agents.filter(a=>a.teamId===team.id).sort((a,b)=>a.number-b.number).map(a=>{const order=data.orders.find(o=>o.agentId===a.id&&o.state==='PENDING');const latestSetup=data.events.filter(e=>e.agentId===a.id&&e.type==='AGENT_CHAT_SETUP_STARTED').sort((x,y)=>x.createdAt.localeCompare(y.createdAt)).at(-1);const setupRetryAuthorized=Boolean(latestSetup&&data.events.some(e=>e.agentId===a.id&&e.type==='AGENT_CHAT_SETUP_RETRY_AUTHORIZED'&&e.detail===latestSetup.id));return <section className="panel agent" key={a.id}><div className="agenthead"><strong>{a.chatName??`A${a.number} · ${a.role}`}</strong><span className="state">{a.state}</span></div>{a.chatName&&<small>{`A${a.number} · ${a.role}`}</small>}<div className="buttons">{!a.chatUrl&&<button disabled={busy} onClick={()=>void run(()=>chatAdapter.openNew())}>New chat</button>}{a.chatUrl&&<button disabled={busy} onClick={()=>void run(()=>chatAdapter.openExisting(a.chatUrl!))}>Open saved chat</button>}</div>{!a.chatUrl&&latestSetup&&!setupRetryAuthorized&&<><p className="error">A setup attempt may already have reached ChatGPT. Inspect its tabs first; retry only if no setup message was sent.</p><button disabled={busy} onClick={()=>{if(window.confirm('I checked ChatGPT and confirmed the previous setup prompt was not sent. Allow one retry?'))void run(()=>authorizeChatSetupRetry(a.id),'One setup retry authorized. Start the approved plan again.');}}>Authorize retry after checking ChatGPT</button></>}{!a.chatUrl&&<><input aria-label={`A${a.number} chat URL`} placeholder="https://chatgpt.com/c/…" value={urls[a.id]??''} onChange={e=>setUrls({...urls,[a.id]:e.target.value})}/><button disabled={busy} onClick={()=>void run(async()=>{const url=await chatAdapter.activeChatUrl();setUrls(old=>({...old,[a.id]:url}));},'Active URL captured. Verify it before registering.')}>Use active chat URL</button><button disabled={busy||!urls[a.id]} onClick={()=>void run(()=>registerChat(a.id,urls[a.id]))}>Register chat</button></>}
 {a.chatUrl&&a.state!=='WORKING'&&a.state!=='COMPLETED'&&<details className="event"><summary>Recover missing chat and resume A{a.number}</summary><p>To recover a missing chat, create/open its replacement, then register the new link here. The prior link and task identity stay in history.</p><input aria-label={`A${a.number} replacement chat URL`} placeholder="New https://chatgpt.com/c/… link" value={replacementUrls[a.id]??''} onChange={e=>setReplacementUrls({...replacementUrls,[a.id]:e.target.value})}/><button disabled={busy} onClick={()=>void run(async()=>{const url=await chatAdapter.activeChatUrl();setReplacementUrls(old=>({...old,[a.id]:url}));},'Active URL captured. Verify that it is the replacement chat.')}>Use active chat URL as replacement</button><button disabled={busy||!replacementUrls[a.id]} onClick={()=>{if(window.confirm('Replace this agent’s saved chat link? The old link will remain in history and the task identity will be preserved.'))void run(()=>replaceChat(a.id,replacementUrls[a.id]));}}>Replace saved chat link</button><button disabled={busy} onClick={()=>void run(async()=>{const brief=await getResumeBrief(a.id);await chatAdapter.copyPrompt(brief);},'Recovery context copied.')}>Copy recovery</button><button disabled={busy} onClick={()=>void run(async()=>openChatRecoveryDraft(await getResumeBrief(a.id)),'Recovery draft opened in ChatGPT.')}>Open recovery draft</button></details>}
 {!team.finalizedAt&&a.chatUrl&&!order&&a.state!=='WORKING'&&a.state!=='COMPLETED'&&<><textarea aria-label={`A${a.number} continuation prompt`} placeholder="Optional custom continuation prompt" value={custom[a.id]??''} onChange={e=>setCustom({...custom,[a.id]:e.target.value})}/><button disabled={busy||batch?.paused} onClick={()=>void run(()=>queuePrompt(a.id,custom[a.id]?.trim()||undefined))}>Queue prompt</button></>}
 {order&&<div className="order"><strong>{executionPhase(order,a)} · Cycle {order.cycleNumber??team.cycleNumber??0}</strong>{order.handoffAt&&<p role="alert">Handoff prepared; submission is uncertain. Inspect the saved chat. Confirm sent only if submitted, or cancel only if definitely unsent. Do not resend blindly.</p>}<pre>{order.prompt}</pre><div className="buttons"><button disabled={busy||batch?.paused||Boolean(order.handoffAt)} onClick={()=>{if(window.confirm('Inspect the registered chat first. AgentSync will reuse this order’s delivery ID to avoid a duplicate if it is already present. Retry sending this pending prompt?'))void run(()=>chatAdapter.retryPendingOrder(order.id),'Pending prompt was sent and confirmed by AgentSync.');}}>Retry through AgentSync</button><button disabled={busy||batch?.paused||Boolean(order.handoffAt)} onClick={()=>void run(async()=>{const prompt=await getPendingPrompt(order.id);try{await chatAdapter.copyPrompt(prompt);}catch{throw new Error('Clipboard write failed after recording handoff. Inspect the saved chat; cancel only if definitely unsent.');}},'Prompt copied. Verify the saved chat and submit once, then confirm sent.')}>Prepare and copy prompt</button><button disabled={busy} onClick={()=>{if(window.confirm('Confirm you have manually submitted this prompt in the correct ChatGPT conversation.'))void run(async()=>{const observation=await db.bridgeObservations.get(a.id);await confirmOrder(order.id,undefined,observation?.latestMessageId);});}}>Confirm sent</button><button disabled={busy} onClick={()=>{if(window.confirm('Cancel only if this prompt has NOT been submitted.'))void run(()=>cancelOrder(order.id));}}>Cancel order</button></div></div>}
 {a.state==='WORKING'&&<button disabled={busy} onClick={()=>void run(()=>markStopped(a.id))}>Report generation stopped</button>}</section>;})}
 <ProtocolPanel key={team.id} team={team} agents={data.agents.filter(a=>a.teamId===team.id)}/>
  </>}</section>:activeTab==='bridge'?<section role="tabpanel" id="panel-bridge" aria-labelledby="tab-bridge"><LocalMcpPanel/><RepositoryTestPanel disabled={busy}/></section>:activeTab==='history'?<section role="tabpanel" id="panel-history" aria-labelledby="tab-history"><HistoryTab batches={data.batches} teams={data.teams} agents={data.agents} orders={data.orders} events={data.events} history={data.history}/></section>:activeTab==='permissions'?<section role="tabpanel" id="panel-permissions" aria-labelledby="tab-permissions"><PermissionsTab onError={handlePermissionError}/></section>:activeTab==='timing'?<section role="tabpanel" id="panel-timing" aria-labelledby="tab-timing"><TimingSettingsTab busy={busy}/></section>:<section role="tabpanel" id="panel-settings" aria-labelledby="tab-settings"><SettingsTab logs={settingsLogs} busy={busy} onClearAll={()=>{if(window.confirm('Clear all AgentSync tasks, chats, execution records, history, settings and error logs from this browser profile? This cannot be undone. Granted site permissions will remain enabled.'))void run(clearAllData,'');}} onError={handlePermissionError}/></section>}{activeTab!=='bridge'&&<div hidden><LocalMcpPanel/></div>}</main>;
}

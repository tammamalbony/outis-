import {browser} from 'wxt/browser';
import {fingerprint,WorkerExecutor,type JournalPort,type WorkerJournal} from './v2-worker-executor';
import type {CleanupCommand,CleanupJournal,CleanupJournalPort,ClientIdentity,PromptCommand,TodoInput,WorkflowView,WorkerServerPort} from './v2-worker-port';
import {v2ChromeCleanupPort,v2ChromeWorkerPort} from './v2-chrome-worker';
import {loadTimingSettings} from './extension-settings';
import {chatAdapter} from './chat-adapter';
import {reportLiveDetectors} from './v2-http-port';

const prefix='agentsync.v2.';
export const v2InstallationKey=prefix+'installation';
const installationKey=v2InstallationKey;
const journalPrefix=prefix+'prompt.';
const cleanupJournalPrefix=prefix+'cleanup.';
const inputPrefix=prefix+'todo.';
const viewsKey=prefix+'workflowViews';
const clientKey=prefix+'client';
const journalKey=(promptId:string)=>journalPrefix+encodeURIComponent(promptId);
const cleanupJournalKey=(operationId:string)=>cleanupJournalPrefix+encodeURIComponent(operationId);
export const v2Journal:JournalPort={
  async get(promptId){const k=journalKey(promptId);return (await browser.storage.local.get(k))[k] as WorkerJournal|undefined;},
  async put(value){await browser.storage.local.set({[journalKey(value.command.promptId)]:value});},
  async list(){
    const stored=await browser.storage.local.get(null);
    return Object.entries(stored).filter(([key])=>key.startsWith(journalPrefix)).map(([,value])=>value as WorkerJournal);
  },
};
export const v2CleanupJournal:CleanupJournalPort={
  async get(operationId){const key=cleanupJournalKey(operationId);return (await browser.storage.local.get(key))[key] as CleanupJournal|undefined;},
  async put(value){await browser.storage.local.set({[cleanupJournalKey(value.command.cleanupOperationId)]:value});},
};
export type TodoContext=Omit<TodoInput,'requestId'|'name'|'content'>;
type StoredTodo={input:TodoInput;receipt?:{workflowId:string;duplicate:boolean}};
export type CachedWorkflowViews={clientId:string;observedAt:string;workflows:WorkflowView[]};
/**
 * Construct exactly once in the background service worker after the authenticated
 * v2 transport is configured. The legacy upload and Dexie team paths remain intact.
 * A transport failure cannot fall back to legacy dispatch.
 */
export class ExtensionWorkflowClient {
  private identity?:Promise<ClientIdentity>;
  private tick?:Promise<void>;
  private executor?:WorkerExecutor;
  private uploading=new Map<string,Promise<{workflowId:string;duplicate:boolean}>>();
  constructor(private readonly server:WorkerServerPort,private readonly capacity=2){
    if(!Number.isInteger(capacity)||capacity<1||capacity>5)throw new Error('Invalid worker capacity.');
  }
  private async register():Promise<ClientIdentity>{
    if(this.identity)return this.identity;
    const operation=(async()=>{
      const values=await browser.storage.local.get([installationKey,clientKey]);
      let installationId: string|undefined=typeof values[installationKey]==='string'?values[installationKey] as string:undefined;
      if(typeof installationId!=='string'||!installationId){
        installationId=crypto.randomUUID();
        await browser.storage.local.set({[installationKey]:installationId});
      }
      const identity=await this.server.register(installationId);
      if(identity.installationId!==installationId||!identity.clientId)throw new Error('Server registration identity mismatch.');
      const previous=values[clientKey] as ClientIdentity|undefined;
      if(previous&&previous.clientId!==identity.clientId)throw new Error('Server returned a different client identity; reconcile old ownership first.');
      await browser.storage.local.set({[clientKey]:identity});
      return identity;
    })();
    this.identity=operation;
    try{return await operation;}catch(error){this.identity=undefined;throw error;}
  }
  async upload(files:readonly {name:string;content:string}[],context:TodoContext){
    if(!files.length)throw new Error('Choose one or more TODO files.');
    if(!/^[\w.-]+\/[\w.-]+$/.test(context.repository)||!context.baseBranch.trim())throw new Error('Repository and base branch are required.');
    if(!['NEVER','EXPLICIT_APPROVAL'].includes(context.mergePolicy)||!['RETAIN','ARCHIVE_AFTER_CLOSEOUT','DELETE_AFTER_CLOSEOUT'].includes(context.cleanupPolicy))
      throw new Error('Explicit merge and cleanup policies are required.');
    const client=await this.register();
    const receipts=[];
    for(const file of files){
      const body=file.content;
      if(!body.trim()||new TextEncoder().encode(body).length>300*1024)throw new Error('TODO file is empty or exceeds 300 KiB.');
      // Include all policy and repository fields in the idempotency key. Raw TODO is
      // retained independently of task parsing; one workflow is submitted per file.
      const data={name:file.name,content:body,repository:context.repository,baseBranch:context.baseBranch,
        instructions:context.instructions,...(context.chromeProfile?{chromeProfile:context.chromeProfile}:{}),requirements:[...context.requirements],preferences:[...context.preferences],
        permissions:[...context.permissions],mergePolicy:context.mergePolicy,cleanupPolicy:context.cleanupPolicy};
      const requestId=await fingerprint(JSON.stringify([client.clientId,data]));
      const key=inputPrefix+requestId;
      let operation=this.uploading.get(requestId);
      if(!operation){
        operation=(async()=>{
          const input:TodoInput={requestId,...data};
          const saved=(await browser.storage.local.get(key))[key] as StoredTodo|undefined;
          if(saved&&JSON.stringify(saved.input)!==JSON.stringify(input))throw new Error('Conflicting local upload journal.');
          if(saved?.receipt)return saved.receipt;
          await browser.storage.local.set({[key]:{input}});
          const receipt=await this.server.uploadTodo(client,input);
          if(!receipt.workflowId)throw new Error('Upload not acknowledged.');
          await browser.storage.local.set({[key]:{input,receipt}});
          return receipt;
        })().finally(()=>this.uploading.delete(requestId));
        this.uploading.set(requestId,operation);
      }
      receipts.push(await operation);
    }
    return receipts;
  }
  async cachedViews():Promise<CachedWorkflowViews|undefined>{
    return (await browser.storage.local.get(viewsKey))[viewsKey] as CachedWorkflowViews|undefined;
  }
  async synchronize():Promise<void>{
    if(this.tick)return this.tick;
    this.tick=this.run().finally(()=>{this.tick=undefined;});
    return this.tick;
  }
  private async run():Promise<void>{
    const client=await this.register();
    try{await this.server.heartbeat(client);}catch(error){this.identity=undefined;throw error;}
    try{
      const tabs=await browser.tabs.query({active:true,lastFocusedWindow:true});
      const tab=tabs[0];
      const observation=tab?.id!==undefined && tab.url?.startsWith('https://chatgpt.com/')
        ? await chatAdapter.readCommonObservation(tab.id) : undefined;
      await reportLiveDetectors(client,observation ? {activity:observation.activity,composer:observation.composer,prompt:observation.prompt,detectors:observation.detectors} :
        {activity:'UNKNOWN',composer:'UNKNOWN',prompt:'UNKNOWN',detectors:{voice:null,arrow:null,stop:null}});
    }catch{/* Detector reporting must not interrupt workflow execution. */}
    const workflows=await this.server.listWorkflows(client);
    await browser.storage.local.set({[viewsKey]:{clientId:client.clientId,observedAt:new Date().toISOString(),workflows}});
    if(!this.executor){
      const timing=await loadTimingSettings();
      this.executor=new WorkerExecutor(this.server,v2ChromeWorkerPort,v2Journal,Math.max(1000,timing.assistantStableMs));
    }
    const commands=await this.server.poll(client);
    const pending=(await v2Journal.list()).filter(j=>j.phase!=='ACKED');
    const owned=commands.filter(command=>command.ownerClientId===client.clientId);
    const unique=new Map<string,PromptCommand>();
    for(const command of owned){
      if(unique.has(command.conversationId))continue;
      unique.set(command.conversationId,command);
    }
    // Prioritize recovery/monitoring to avoid a busy workflow starving existing work.
    const active=new Set(pending.map(j=>j.command.conversationId));
    const ordered=[...unique.values()].sort((a,b)=>Number(active.has(b.conversationId))-Number(active.has(a.conversationId)));
    const existing=ordered.filter(c=>active.has(c.conversationId));
    const newCommands=ordered.filter(c=>!active.has(c.conversationId)).slice(0,Math.max(0,this.capacity-active.size));
    const selected=[...existing,...newCommands].slice(0,this.capacity);
    // The server uses workflow-wide expectedVersion. Serialize commands so two
    // workers in one workflow cannot race state transitions from this client.
    for(const command of selected){
      try{await this.executor.step(client,command);}
      catch(error){
        const reason=error instanceof Error?error.message:'Worker operation failed.';
        await this.server.reportRecovery(client,command,{
          action:'CLIENT_RECONCILIATION_REQUIRED',outcome:'BLOCKED',evidence:reason.slice(0,1000),retryAllowed:false,
        },command.promptId+':client-error:'+await fingerprint(reason)).catch(()=>{/* disconnected; journal remains */});
      }
    }
    for(const command of await this.server.pollCleanup(client))await this.runCleanup(client,command);
  }
  private async runCleanup(client:ClientIdentity,command:CleanupCommand):Promise<void>{
    let journal=await v2CleanupJournal.get(command.cleanupOperationId);
    const save=async()=>{if(journal)await v2CleanupJournal.put(journal);};
    const finish=async(result:NonNullable<CleanupJournal['result']>,evidence:string)=>{
      journal={command,phase:'RESULT',result,evidence,observedAt:new Date().toISOString(),tabId:journal?.tabId};await save();
      await this.server.cleanupResult(client,command,result,evidence,command.cleanupOperationId+':result');
      await this.server.ackCleanup(client,command,command.commandId+':cleanup-ack');
      journal.phase='ACKED';await save();
    };
    try{
      if(command.serverState==='DELETED'||command.serverState==='ARCHIVED'||command.serverState==='PRESENT'||command.serverState==='FAILED'||command.serverState==='UNCERTAIN'){
        if(!command.acknowledged)await this.server.ackCleanup(client,command,command.commandId+':cleanup-ack');
        journal={command,phase:'ACKED',result:command.serverState,evidence:'Server already has a durable cleanup result.'};await save();return;
      }
      if(journal?.phase==='ACKED')return;
      if(journal?.phase==='RESULT'){
        await this.server.cleanupResult(client,command,journal.result!,journal.evidence??'Saved cleanup result.',command.cleanupOperationId+':result');
        await this.server.ackCleanup(client,command,command.commandId+':cleanup-ack');journal.command=command;journal.phase='ACKED';await save();return;
      }
      if(journal&&(journal.phase==='INTENDED'||journal.phase==='ATTEMPTED')){
        await finish('UNCERTAIN','A prior cleanup intent exists without a durable confirmed result. The cleanup action will not be retried.');return;
      }
      if(!command.dispatchAllowed||command.serverState!=='AUTHORIZED')return;
      const observation=await v2ChromeCleanupPort.inspect(command);
      if(observation.conversationUrl!==command.conversationUrl){await finish('UNCERTAIN','Observed conversation URL did not match the exact server-authorized reference.');return;}
      journal={command,phase:'PREPARED',tabId:observation.tabId,evidence:observation.evidence};await save();
      if(observation.state==='PRESENT')return;
      if(observation.state!=='READY'||observation.tabId===undefined){await finish('UNCERTAIN',observation.evidence);return;}
      if(!journal.evidence)journal.evidence=observation.evidence;
      await this.server.cleanupIntent(client,command,observation.evidence,command.cleanupOperationId+':intent');
      journal.phase='INTENDED';await save();
      // Persist the no-retry boundary before the sole cleanup attempt.
      journal.phase='ATTEMPTED';await save();
      let outcome:{result:NonNullable<CleanupJournal['result']>;evidence:string};
      try{outcome=await v2ChromeCleanupPort.archive(command,observation.tabId);}
      catch(error){outcome={result:'UNCERTAIN',evidence:error instanceof Error?error.message:'Cleanup action outcome is uncertain.'};}
      await finish(outcome.result,outcome.evidence);
    }catch(error){
      if(journal?.phase==='RESULT')return;
      const reason=error instanceof Error?error.message:'Cleanup processing failed.';
      // Once intent may have reached the server, a lost acknowledgment is ambiguous.
      // Persist UNCERTAIN before reporting it; never click Archive again.
      await finish('UNCERTAIN',(journal?.evidence?journal.evidence+'\n':'')+reason).catch(()=>{/* durable local journal remains for exact result replay */});
    }
  }
}

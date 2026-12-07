import {browser} from 'wxt/browser';
import {fingerprint,WorkerExecutor,type JournalPort,type WorkerJournal} from './v2-worker-executor';
import type {CleanupCommand,CleanupJournal,CleanupJournalPort,ClientIdentity,PromptCommand,WorkerServerPort} from './v2-worker-port';
import {v2ChromeCleanupPort,v2ChromeWorkerPort} from './v2-chrome-worker';
import {loadTimingSettings} from './extension-settings';
import {chatAdapter} from './chat-adapter';
import {reportLiveDetectors} from './v2-http-port';

const prefix='agentsync.v2.';
export const v2InstallationKey=prefix+'installation';
const installationKey=v2InstallationKey;
const journalPrefix=prefix+'prompt.';
const cleanupJournalPrefix=prefix+'cleanup.';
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
/**
 * Construct exactly once in the background service worker after the authenticated
 * v2 transport is configured. Intake and workflow decisions live on the server;
 * a transport failure cannot fall back to a local workflow queue.
 */
export class ExtensionWorkflowClient {
  private identity?:Promise<ClientIdentity>;
  private tick?:Promise<void>;
  private executor?:WorkerExecutor;
  constructor(private readonly server:WorkerServerPort){}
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
    if(!this.executor){
      const timing=await loadTimingSettings();
      this.executor=new WorkerExecutor(this.server,v2ChromeWorkerPort,v2Journal,Math.max(1000,timing.assistantStableMs));
    }
    const pending=(await v2Journal.list()).filter(j=>j.phase!=='ACKED');
    const activeConversationIds=[...new Set(pending.map(j=>j.command.conversationId))].slice(0,5);
    const commands=await this.server.poll(client,activeConversationIds);
    // The server applies capacity, ownership, pause and recovery priority before
    // returning this queue. The extension executes grants in order and does not
    // choose, reorder, or drop workflow commands locally.
    for(const command of commands){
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

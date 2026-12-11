import {browser} from 'wxt/browser';
import {fingerprint} from './v2-worker-executor';
import {localMcpTokenKey} from './local-mcp-client';
import {exactConversation} from './v2-worker-executor';
import {promptContentForRecord,requireMatchingPrompt} from './v2-prompt-recovery';
import type {CleanupCommand,CleanupOutcome,ClientIdentity,PromptCommand,RawCapture,RecoveryObservation,ResponseReceipt,SubmissionEvidence,WorkerServerPort} from './v2-worker-port';
import type {CommonChatObservation} from './chat-observation';
const base='http://127.0.0.1:8765/api/v2/';
const credentialKey='agentsync.v2.credential';
const mutationPrefix='agentsync.v2.mutation.';
type Json=Record<string,unknown>;
type Credential=ClientIdentity&{token:string;pairingDerived?:true};
function object(value:unknown):Json{if(!value||typeof value!=='object'||Array.isArray(value))throw new Error('Invalid v2 server response.');return value as Json;}
function string(value:unknown):string{if(typeof value!=='string'||!value.trim())throw new Error('Missing v2 server response field.');return value;}
function version(value:unknown):number{if(typeof value!=='number'||!Number.isSafeInteger(value)||value<0)throw new Error('Invalid v2 state version.');return value;}
function array(value:unknown):unknown[]{if(!Array.isArray(value))throw new Error('Invalid v2 server list.');return value;}
function correlation(c:PromptCommand){return {agentId:c.agentId,conversationId:c.conversationId,ownershipEpoch:c.ownershipEpoch,
  promptId:c.promptId,taskId:c.taskId,...(c.agentSlot==='A0'?{}:{roundId:c.roundId,executionId:c.executionId}),...(c.blockerMessageId?{blockerMessageId:c.blockerMessageId}:{})};}
async function restrictStorage(){
  const storage=browser.storage.local as typeof browser.storage.local&{setAccessLevel?:(settings:{accessLevel:'TRUSTED_CONTEXTS'})=>Promise<void>};
  if(!storage.setAccessLevel)throw new Error('This Chrome version cannot restrict credential storage.');
  await storage.setAccessLevel({accessLevel:'TRUSTED_CONTEXTS'});
}
async function request(operation:string,body:Json,token?:string):Promise<Json>{
  const payload=JSON.stringify(body);
  if(new TextEncoder().encode(payload).length>300*1024)throw new Error('Request exceeds 300 KiB.');
  const response=await fetch(base+operation,{method:'POST',headers:{'Content-Type':'application/json',...(token?{Authorization:'Bearer '+token}:{})},body:payload,cache:'no-store',redirect:'error',signal:AbortSignal.timeout(15_000)});
  let result:Json;try{result=object(await response.json());}catch{throw new Error('AgentSync v2 returned invalid JSON (HTTP '+response.status+').');}
  if(!response.ok||result.ok!==true){const error=result.error&&typeof result.error==='object'?result.error as Json:{};
    if(operation==='register_paired_extension'&&response.status===401)throw new Error('Pair this Chrome profile in Local MCP and refresh Workflows.');
    const code=typeof error.code==='string'&&/^[A-Z_]{1,60}$/.test(error.code)?error.code:'REQUEST_FAILED';
    throw new Error('AgentSync v2 '+operation+' failed: '+code+' (HTTP '+response.status+').');}
  return result;
}
async function credential(client?:ClientIdentity):Promise<Credential>{
  await restrictStorage();const saved=(await browser.storage.local.get(credentialKey))[credentialKey] as Credential|undefined;
  if(!saved?.token||!saved.clientId||!saved.installationId)throw new Error('Pair this Chrome profile in Local MCP.');
  if(client&&(saved.clientId!==client.clientId||saved.installationId!==client.installationId))throw new Error('V2 client identity changed.');return saved;
}

export async function reportLiveDetectors(client:ClientIdentity, state:CommonChatObservation):Promise<void>{
  const c=await credential(client);
  await request('detector_status',state,c.token);
}
async function status(c:Credential,workflowId:string):Promise<Json>{return request('status',{workflowId},c.token);}
async function readRecord(c:Credential,workflowId:string,kind:'PROMPT'|'RESPONSE',ref:string):Promise<Json>{
  let offset=0,content='',fingerprintValue='';
  while(true){const page=await request('read_record',{workflowId,kind,ref,offset,limit:4096},c.token);
    if(page.ref!==ref||page.kind!==kind||typeof page.content!=='string'||typeof page.fingerprint!=='string')throw new Error('Invalid v2 record page.');
    if(fingerprintValue&&fingerprintValue!==page.fingerprint)throw new Error('Record fingerprint changed during read.');fingerprintValue=page.fingerprint;
    content+=page.content;if(new TextEncoder().encode(content).length>300_000)throw new Error('Server record exceeds the supported size.');
    if(page.nextOffset===null||page.nextOffset===undefined)break;
    if(typeof page.nextOffset!=='number'||page.nextOffset!==offset+Array.from(page.content).length)throw new Error('Invalid v2 record continuation.');offset=page.nextOffset;
  }
  if(await fingerprint(content)!==fingerprintValue)throw new Error('V2 record content fingerprint mismatch.');return {ref,kind,content,fingerprint:fingerprintValue};
}
type MutationReceipt={request?:Json;result?:Json;intentFingerprint?:string|null};
async function mutationReceipt(c:Credential,operation:string,key:string):Promise<MutationReceipt|undefined>{
  const result=await request('mutation_receipt',{operation,idempotencyKey:key},c.token);
  if(result.found!==true)return undefined;
  return {request:result.request&&typeof result.request==='object'?object(result.request):undefined,
    result:result.result&&typeof result.result==='object'?object(result.result):undefined,
    intentFingerprint:typeof result.intentFingerprint==='string'?result.intentFingerprint:null};
}
function withIntent(body:Json,intentFingerprint:string):Json{return {...body,_clientIntentFingerprint:intentFingerprint};}
async function validateReceipt(receipt:MutationReceipt,intentFingerprint:string):Promise<Json>{
  if(receipt.intentFingerprint&&receipt.intentFingerprint!==intentFingerprint)throw new Error('Server recorded a different mutation intent. Reconcile before retrying.');
  if(!receipt.result)throw new Error('Server mutation receipt has no result. Reconcile before retrying.');
  return receipt.result;
}
/** The server owns the durable exact request and result; Chrome stores no workflow mutation journal. */
async function mutate(c:Credential,operation:string,key:string,bodyWithoutVersion:Json):Promise<Json>{
  const intentFingerprint=await fingerprint(JSON.stringify({operation,bodyWithoutVersion}));
  const prior=await mutationReceipt(c,operation,key);
  if(prior)return validateReceipt(prior,intentFingerprint);
  const workflowId=operation==='message'?object(bodyWithoutVersion.message).workflowId:bodyWithoutVersion.workflowId;
  const current=await status(c,string(workflowId));
  const body=withIntent({...bodyWithoutVersion,expectedVersion:version(current.version)},intentFingerprint);
  return request(operation,body,c.token);
}
async function createMutation(c:Credential,operation:string,key:string,body:Json):Promise<Json>{
  const intentFingerprint=await fingerprint(JSON.stringify({operation,body}));
  const prior=await mutationReceipt(c,operation,key);
  if(prior)return validateReceipt(prior,intentFingerprint);
  return request(operation,withIntent(body,intentFingerprint),c.token);
}
async function migrateLegacyMutationJournals(c:Credential):Promise<void>{
  const stored=await browser.storage.local.get(null);
  for(const [storageKey,value] of Object.entries(stored)){
    if(!storageKey.startsWith(mutationPrefix))continue;
    let identity:string,operation:string,key:string;
    try{
      const parts=decodeURIComponent(storageKey.slice(mutationPrefix.length)).split(':');
      identity=parts.shift()??'';operation=parts.shift()??'';key=parts.join(':');
    }catch{continue;}
    if(identity!==c.clientId||!operation||!key)continue;
    const saved=value as {body?:Json};
    const prior=await mutationReceipt(c,operation,key);
    if(prior){await browser.storage.local.remove(storageKey);continue;}
    if(!saved?.body)continue;
    await request(operation,saved.body,c.token);
    await browser.storage.local.remove(storageKey);
  }
}
async function sendMessage(c:Credential,workflowId:string,type:string,payload:Json,corr:Json,key:string):Promise<Json>{
  const reserveKey=key+':reserve';
  const reserved=await mutate(c,'reserve',reserveKey,{workflowId,kind:'MESSAGE',idempotencyKey:reserveKey});
  const messageId=string(reserved.id);
  const prior=await mutationReceipt(c,'message',key);
  const sentAt=prior?.request?.message?string(object(prior.request.message).sentAt):new Date().toISOString();
  const message={schemaVersion:'2.0',messageId,type,workflowId,actor:{kind:'EXTENSION',clientId:c.clientId},
    sentAt,idempotencyKey:key,correlation:corr,payload};
  return mutate(c,'message',key,{idempotencyKey:key,message});
}
async function recordEvidence(c:Credential,workflowId:string,content:string,key:string):Promise<string>{
  const result=await mutate(c,'record',key,{workflowId,kind:'EVIDENCE',content,idempotencyKey:key});return string(result.ref);
}
async function recordPrompt(c:Credential,command:PromptCommand):Promise<PromptCommand>{
  const key=command.commandId+':prompt:'+command.stage+':'+command.executionId;
  const saved=await mutationReceipt(c,'record',key);
  const content=promptContentForRecord(command.prompt,saved?.request?{body:saved.request}:undefined);
  const result=await mutate(c,'record',key,{workflowId:command.workflowId,kind:'PROMPT',content,
    idempotencyKey:key,correlation:{agentId:command.agentId,conversationId:command.conversationId,ownershipEpoch:command.ownershipEpoch,
      taskId:command.taskId,...(command.agentSlot==='A0'?{}:{roundId:command.roundId,executionId:command.executionId}),...(command.blockerMessageId?{blockerMessageId:command.blockerMessageId}:{})},stage:command.stage,...(command.agentSlot==='A0'&&command.stage==='D_FOLLOW_UP'?{replyCommandId:command.commandId}:{})});
  const promptFingerprint=string(result.fingerprint);
  await requireMatchingPrompt(content,promptFingerprint,fingerprint);
  return {...command,prompt:content,promptId:string(result.ref),promptFingerprint,stateVersion:version(result.version)};
}
function commandFrom(payload:Json,commandId:string,ownerClientId:string,stateVersion:number,stage:PromptCommand['stage'],promptId:string,prompt:string,promptFingerprint:string,dispatchAllowed:boolean):PromptCommand{
  const assignment=object(payload.assignment);
  return {commandId,ownerClientId,stateVersion,workflowId:string(payload.workflowId),taskId:string(payload.taskId),roundId:string(payload.roundId),
    executionId:string(payload.executionId),agentId:string(payload.agentId),conversationId:string(payload.conversationId),ownershipEpoch:version(payload.ownershipEpoch),
    promptId,leaseExpiresAt:'',agentSlot:string(assignment.agentSlot) as PromptCommand['agentSlot'],stage,prompt,promptFingerprint,dispatchAllowed,
    assignment,repository:typeof payload.repository==='string'?payload.repository:undefined,baseBranch:typeof payload.baseBranch==='string'?payload.baseBranch:undefined};
}
const leaseKey=(commandId:string,epoch:number)=>commandId+':lease:'+Math.floor(Date.now()/30_000)+':'+epoch;
export async function relayA0Reply(workflowId:string,conversationId:string,conversationUrl:string,messageId:string,raw:string):Promise<void>{
  const c=await credential();
  const key=await fingerprint(JSON.stringify([workflowId,conversationId,conversationUrl,messageId,raw]));
  await createMutation(c,'observe_a0_response',key,{workflowId,conversationId,conversationUrl,messageId,content:raw,idempotencyKey:key});
}

export async function submitA0Report(workflowId:string,raw:string):Promise<string>{
  const c=await credential();
  const key=await fingerprint(JSON.stringify([workflowId,raw]));
  const result=await createMutation(c,'submit_a0_report_text',key,{workflowId,content:raw,idempotencyKey:key});
  return string(result.reportId);
}

export async function workflowChatRecovery(workflowId:string,conversationId:string):Promise<string>{
  const c=await credential();
  const recovery=await request('chat_recovery_brief',{workflowId,conversationId},c.token);
  return string(recovery.brief);
}

export const v2HttpPort:WorkerServerPort={
  async register(installationId){
    await restrictStorage();
    const values=await browser.storage.local.get([credentialKey,localMcpTokenKey]);
    let saved=values[credentialKey] as Credential|undefined;
    if(!saved||saved.pairingDerived){
      const pairing=values[localMcpTokenKey];
      if(typeof pairing!=='string'||!pairing)throw new Error('Pair this Chrome profile in Local MCP before opening workflows.');
      const result=await request('register_paired_extension',{installationId},pairing);
      saved={clientId:string(result.clientId),installationId,token:string(result.token),pairingDerived:true};
      await browser.storage.local.set({[credentialKey]:saved});
    }
    if(saved.installationId!==installationId)throw new Error('V2 installation identity mismatch.');
    const result=await request('heartbeat',{},saved.token);
    if(result.clientId!==saved.clientId)throw new Error('V2 server client identity mismatch.');
    await migrateLegacyMutationJournals(saved);
    return {clientId:saved.clientId,installationId};
  },
  async heartbeat(client){const c=await credential(client);const result=await request('heartbeat',{},c.token);if(result.clientId!==c.clientId)throw new Error('V2 heartbeat identity mismatch.');},
  async poll(client,activeConversationIds){
    const c=await credential(client);const queue={limit:10,activeConversationIds:[...activeConversationIds]};
    const result=await request('commands',queue,c.token),commands:PromptCommand[]=[];
    const commandRows=array(result.commands).map(object),seen=new Set(commandRows.map(r=>r.commandId));
    const history=await request('commands',{...queue,includeAcknowledged:true},c.token);
    for(const raw of array(history.commands)){const row=object(raw);
      if(row.kind==='WORKER_DECISION'&&row.acknowledged!==true&&!seen.has(String(row.commandId))){commandRows.push(row);seen.add(String(row.commandId));}}
    for(const raw of commandRows){
      let row=object(raw);const isReply=row.kind==='A0_COORDINATOR_REPLY',isA0=isReply||row.kind==='A0_TASK_HANDOFF';if(!isA0&&row.kind!=='WORKER_ASSIGNMENT'&&row.kind!=='WORKER_FINISH'&&row.kind!=='WORKER_DECISION')continue;let payload=object(row.payload);if(payload.workflowId!==row.workflowId)continue;
      if(isA0&&row.reclaimable===true){
        const key=string(row.commandId)+':claim:'+version(payload.ownershipEpoch);
        await mutate(c,'claim_initialization',key,{workflowId:string(row.workflowId),commandId:string(row.commandId),idempotencyKey:key});
        const updated=await request('commands',queue,c.token);
        const claimed=array(updated.commands).map(object).find(item=>item.commandId===row.commandId);
        if(!claimed)continue;
        row=claimed;payload=object(row.payload);
      }
      const s=await status(c,string(row.workflowId));const agents=array(s.agents).map(object),agent=agents.find(a=>a.agentId===payload.agentId);if(!agent)continue;
      const owned=array(s.ownedConversations).map(object).find(v=>v.conversationId===payload.conversationId);if(!owned)continue;
      // A stale lease on another workflow must not abort this batch at renewal.
      if(owned.leaseExpired===true&&row.dispatchAllowed!==true&&row.reclaimable!==true)continue;
      const prior=array(owned.prompts).map(object);
      const isFinish=row.kind==='WORKER_FINISH',isDecision=row.kind==='WORKER_DECISION';
      const decisionCorrelation=isDecision?object(payload.correlation):undefined;
      if(isDecision&&(payload.scope!=='EXECUTION'||payload.continuationStage!=='D_FOLLOW_UP'||
        decisionCorrelation?.agentId!==payload.agentId||decisionCorrelation?.conversationId!==payload.conversationId||
        decisionCorrelation?.ownershipEpoch!==payload.ownershipEpoch||decisionCorrelation?.taskId!==payload.taskId||
        decisionCorrelation?.roundId!==payload.roundId||decisionCorrelation?.executionId!==payload.executionId||
        typeof payload.blockerMessageId!=='string'))continue;
      const assignment=isA0?{agentSlot:'A0',task:payload.task,repositorySetup:payload.repositorySetup,previousTaskSummary:payload.previousTaskSummary,summary:payload.summary,finishApproved:payload.finishApproved}:isFinish?(payload.promptProtocol&&typeof payload.promptProtocol==='object'?object(payload.promptProtocol):{}):
        isDecision?{agentSlot:agent.slot,role:agent.slot,scope:payload.blocker,decision:payload.decision,selectedOptionId:payload.selectedOptionId}:object(payload.assignment);
      if(typeof row.nextStage!=='string'||!['A_INITIALIZE','B_INSTRUCTIONS','C_WORK','D_FOLLOW_UP','E_FINISH'].includes(row.nextStage))continue;
      const stage=row.nextStage as PromptCommand['stage'];
      // Keep an already prepared prompt through restart. A captured prompt is replayed
      // from the local journal; the status snapshot supplies only its durable reference.
      const current=prior.find(p=>(isReply?p.replyCommandId===row.commandId:isA0?p.taskId===payload.taskId:p.executionId===payload.executionId)&&p.stage===stage&&
        (!isDecision||p.blockerMessageId===payload.blockerMessageId));
      const commandPayload=isA0?{...payload,assignment,executionId:row.commandId,roundId:row.commandId}:isFinish?{...payload,assignment,repository:s.repository,baseBranch:s.baseBranch}:
        isDecision?{...payload,...decisionCorrelation,assignment,repository:s.repository,baseBranch:s.baseBranch}:payload;
      const baseCommand=commandFrom(commandPayload,string(row.commandId),c.clientId,version(s.version),stage,
        current?string(current.promptId):'pending', '',current?string(current.fingerprint):'',row.dispatchAllowed===true);
      if(isDecision){baseCommand.blockerMessageId=string(payload.blockerMessageId);baseCommand.continuationStage='D_FOLLOW_UP';}
      if(typeof owned.providerReference==='string')baseCommand.conversationUrl=owned.providerReference;
      let ready:PromptCommand;
      if(current){const record=await readRecord(c,baseCommand.workflowId,'PROMPT',baseCommand.promptId);
        baseCommand.serverPromptState=typeof current.state==='string'?current.state:undefined;
        baseCommand.observeOnly=payload.observeOnlyPromptId===baseCommand.promptId;
        baseCommand.prompt=string(record.content);baseCommand.promptFingerprint=string(record.fingerprint);ready=baseCommand;
      }else{
        if(row.dispatchAllowed!==true)continue;
        baseCommand.prompt=isReply?string(payload.replyPrompt):
          isA0&&!isReply&&stage==='A_INITIALIZE'?string(payload.initializationPrompt):
          isA0&&!isReply&&stage==='B_INSTRUCTIONS'?string(payload.readinessPrompt):
          isA0&&!isReply&&stage==='C_WORK'?string(payload.taskPrompt):
          row.kind==='WORKER_ASSIGNMENT'&&stage==='A_INITIALIZE'?string(payload.initializationPrompt):
          row.kind==='WORKER_ASSIGNMENT'&&stage==='B_INSTRUCTIONS'?string(payload.readinessPrompt):
          row.kind==='WORKER_ASSIGNMENT'&&(stage==='C_WORK'||stage==='D_FOLLOW_UP')?string(payload.workPrompt):
          isDecision?string(payload.continuationPrompt):
          isFinish?string(payload.finishPrompt):(()=>{throw new Error('Server did not provide a prompt for this stage.');})();
        baseCommand.promptFingerprint=await fingerprint(baseCommand.prompt);
        ready=await recordPrompt(c,baseCommand);
      }
      const renewKey=leaseKey(ready.commandId,ready.ownershipEpoch);
      const lease=await mutate(c,'lease',renewKey,{workflowId:ready.workflowId,agentId:ready.agentId,conversationId:ready.conversationId,
        ownershipEpoch:ready.ownershipEpoch,action:'RENEW',idempotencyKey:renewKey});
      ready.leaseExpiresAt=string(lease.expiresAt);ready.stateVersion=version(lease.version);
      commands.push(ready);
    }
    // A pause removes commands from the dispatch queue. Rehydrate only previously
    // attempted/captured local journals from read-only history so workers can observe
    // or persist already-sent responses; no historical command can authorize Send.
    const values=await browser.storage.local.get(null);
    const journals=Object.entries(values).filter(([key])=>key.startsWith('agentsync.v2.prompt.')).map(([,value])=>value as {command?:PromptCommand;phase?:string});
    if(journals.some(j=>j.command&&['ATTEMPTED','CONFIRMED','CAPTURED'].includes(String(j.phase))&&!seen.has(j.command.commandId))){
      const history=await request('commands',{limit:10,includeAcknowledged:true},c.token);
      const rows=array(history.commands).map(object),byId=new Map(rows.map(row=>[row.commandId,row]));
      for(const journal of journals){const saved=journal.command;if(!saved||!['ATTEMPTED','CONFIRMED','CAPTURED'].includes(String(journal.phase))||seen.has(saved.commandId))continue;
        const row=byId.get(saved.commandId);if(!row||!['A0_TASK_HANDOFF','A0_COORDINATOR_REPLY','WORKER_ASSIGNMENT','WORKER_FINISH'].includes(String(row.kind)))continue;
        if(saved.ownerClientId!==c.clientId||row.workflowId!==saved.workflowId)continue;
        commands.push({...saved,dispatchAllowed:false});seen.add(saved.commandId);
      }
    }
    return commands;
  },
  async chatState(client,workflowId,conversationId){
    const c=await credential(client);
    return await request('chat_state',{workflowId,conversationId},c.token);
  },
  async authorize(client,command,action){
    const c=await credential(client),s=await status(c,command.workflowId);
    const current=await request('commands',{limit:10},c.token);
    let row=array(current.commands).map(object).find(v=>v.commandId===command.commandId);
    if((action==='observe'||command.blockerMessageId)&&!row){
      const historical=await request('commands',{limit:10,includeAcknowledged:true},c.token);
      row=array(historical.commands).map(object).find(v=>v.commandId===command.commandId);
    }
    let decisionGrant=false;
    if(command.blockerMessageId&&row?.kind==='WORKER_DECISION'){
      const payload=object(row.payload),corr=object(payload.correlation);
      const owned=array(s.ownedConversations).map(object).find(v=>v.conversationId===command.conversationId&&v.agentId===command.agentId);
      const prepared=array(owned?.prompts??[]).map(object).some(p=>p.promptId===command.promptId&&p.blockerMessageId===command.blockerMessageId&&
        p.stage===command.stage&&['PREPARED','SUBMISSION_PENDING'].includes(String(p.state))&&p.executionId===command.executionId);
      decisionGrant=payload.blockerMessageId===command.blockerMessageId&&payload.continuationStage===command.stage&&payload.scope==='EXECUTION'&&
        corr.agentId===command.agentId&&corr.conversationId===command.conversationId&&corr.ownershipEpoch===command.ownershipEpoch&&
        corr.taskId===command.taskId&&corr.roundId===command.roundId&&corr.executionId===command.executionId&&
        s.dispatchPaused!==true&&s.state==='EXECUTING_TASKS'&&prepared&&row.workflowId===command.workflowId&&row.currentOwnershipEpoch===command.ownershipEpoch;
    }
    if(!row||row.workflowId!==command.workflowId||
      (action==='submit'&&(object(row.payload).observeOnlyPromptId===command.promptId||row.dispatchAllowed!==true&&!decisionGrant))||
      (action==='observe'&&row.currentOwnershipEpoch!==command.ownershipEpoch))throw new Error('Server command is not authorized for this action.');
    const key=leaseKey(command.commandId,command.ownershipEpoch);
    const lease=await mutate(c,'lease',key,{workflowId:command.workflowId,agentId:command.agentId,conversationId:command.conversationId,
      ownershipEpoch:command.ownershipEpoch,action:'RENEW',idempotencyKey:key});
    const expiresAt=string(lease.expiresAt),valid=Date.parse(expiresAt)>Date.now();
    const conv=array(s.ownedConversations).map(object).find(v=>v.conversationId===command.conversationId);
    const registered=typeof conv?.providerReference==='string'?conv.providerReference:undefined;
    return {commandId:command.commandId,ownerClientId:command.ownerClientId,ownershipEpoch:version(lease.ownershipEpoch),stateVersion:version(lease.version),
      leaseExpiresAt:expiresAt,maySubmit:valid&&object(row.payload).observeOnlyPromptId!==command.promptId&&(row.dispatchAllowed===true||decisionGrant),mayObserve:valid,
      ...(registered?{conversationUrl:registered}:{})};
  },
  async chatAction(client,command,observation,key){
    const c=await credential(client);
    const prior=await mutationReceipt(c,'chat_action',key);
    if(prior?.result?.nextAction==='CREATE_CHAT')return 'FIND_CHAT';
    const result=await mutate(c,'chat_action',key,{workflowId:command.workflowId,agentId:command.agentId,
      conversationId:command.conversationId,ownershipEpoch:command.ownershipEpoch,promptId:command.promptId,
      observation,idempotencyKey:key});
    if(result.promptFingerprint!==command.promptFingerprint)throw new Error('Server chat action prompt mismatch.');
    const actions=['CREATE_CHAT','FIND_CHAT','PREPARE_DRAFT','SUBMIT_PROMPT','RECONCILE_SUBMISSION','WAIT_RESPONSE','CAPTURE_RESPONSE','READ_LAST_MESSAGE'];
    if(typeof result.nextAction!=='string'||!actions.includes(result.nextAction))throw new Error('Server returned an unsupported chat action.');
    return result.nextAction as import('./v2-worker-port').ChatAction;
  },
  async bindConversation(client,command,url,key){
    const c=await credential(client);const evidenceRef=await recordEvidence(c,command.workflowId,JSON.stringify({kind:'VERIFIED_CONVERSATION',url}),key+':evidence');
    await mutate(c,'conversation',key,{workflowId:command.workflowId,agentId:command.agentId,conversationId:command.conversationId,
      ownershipEpoch:command.ownershipEpoch,verifiedProviderReference:url,evidenceRef,idempotencyKey:key});
  },
  async recordSubmission(client,command,evidence:SubmissionEvidence,key){
    const c=await credential(client);await sendMessage(c,command.workflowId,'PROMPT_SUBMISSION',{promptId:command.promptId,agentId:command.agentId,
      conversationId:command.conversationId,stage:command.stage,promptFingerprint:command.promptFingerprint,submissionState:evidence.state},correlation(command),key);
  },
  async reconcileSubmission(client,command,evidence){
    const c=await credential(client);
    const key=command.promptId+':verified-existing-turn'+(command.observeOnly?':'+command.ownershipEpoch:'');
    const evidenceRef=await recordEvidence(c,command.workflowId,JSON.stringify({
      ...evidence,promptFingerprint:command.promptFingerprint,stable:true,
    }),key+':evidence');
    const receipt=await sendMessage(c,command.workflowId,'RECOVERY_REPORT',{
      scope:'PROMPT',action:'SUBMISSION_CONFIRMED',outcome:'RECONCILED',evidenceRefs:[evidenceRef],retryAllowed:false,
    },correlation(command),key);
    if(receipt.promptState!=='SUBMITTED'||receipt.retryAllowed!==false)
      throw new Error('Server did not confirm the existing send.');
  },
  async storeResponse(client,command,capture:RawCapture,key):Promise<ResponseReceipt>{
    const c=await credential(client);const result=await mutate(c,'record',key,{workflowId:command.workflowId,kind:'RESPONSE',content:capture.body,
      idempotencyKey:key,correlation:correlation(command),providerMessageId:capture.providerMessageId});
    return {responseRef:string(result.ref),fingerprint:string(result.fingerprint),capturedAt:capture.capturedAt,providerMessageId:capture.providerMessageId};
  },
  async acceptResponse(client,command,receipt,key){
    const c=await credential(client);const raw=await readRecord(c,command.workflowId,'RESPONSE',receipt.responseRef);
    if(raw.fingerprint!==receipt.fingerprint)throw new Error('Stored response fingerprint changed.');
    const capture={body:string(raw.content),capturedAt:receipt.capturedAt??new Date().toISOString(),providerMessageId:receipt.providerMessageId};
    await sendMessage(c,command.workflowId,'AGENT_RESPONSE',{promptId:command.promptId,agentId:command.agentId,conversationId:command.conversationId,
      responseRef:receipt.responseRef,responseFingerprint:receipt.fingerprint,complete:true,capturedAt:capture.capturedAt,
      ...(capture.providerMessageId?{providerMessageId:capture.providerMessageId}:{})},correlation(command),key+':response');
    if(command.agentSlot==='A0'&&(command.stage==='C_WORK'||command.stage==='D_FOLLOW_UP')){
      await mutate(c,'accept_a0_response',key+':server-a0',{workflowId:command.workflowId,promptId:command.promptId,
        responseRef:receipt.responseRef,ownershipEpoch:command.ownershipEpoch,idempotencyKey:key+':server-a0'});
      return;
    }
    if(command.stage==='A_INITIALIZE'||command.stage==='B_INSTRUCTIONS'){
      await mutate(c,'accept_chrome_ack',key+':server-ack',{workflowId:command.workflowId,promptId:command.promptId,
        responseRef:receipt.responseRef,ownershipEpoch:command.ownershipEpoch,idempotencyKey:key+':server-ack'});
      return;
    }
    await mutate(c,'accept_worker_response',key+':server-result',{workflowId:command.workflowId,promptId:command.promptId,
      responseRef:receipt.responseRef,ownershipEpoch:command.ownershipEpoch,idempotencyKey:key+':server-result'});
  },
  async reportRecovery(client,command,observation:RecoveryObservation,key){
    if(command.observeOnly)key+=':epoch:'+command.ownershipEpoch;
    const c=await credential(client);const evidenceRef=await recordEvidence(c,command.workflowId,JSON.stringify({action:observation.action,outcome:observation.outcome,
      evidence:observation.evidence.slice(0,1000),retryAllowed:false}),key+':evidence');
    if(observation.outcome==='UNCERTAIN'||observation.outcome==='BLOCKED'){
      await sendMessage(c,command.workflowId,'PROMPT_SUBMISSION',{promptId:command.promptId,agentId:command.agentId,
        conversationId:command.conversationId,stage:command.stage,promptFingerprint:command.promptFingerprint,submissionState:'UNCERTAIN'},
        correlation(command),key+':submission-uncertain').catch(()=>{/* preserve evidence; unresolved transitions stay fail-closed */});
    }
    // The server accepts only durable evidence and retryAllowed:false. Recovery never resends.
    await sendMessage(c,command.workflowId,'RECOVERY_REPORT',{scope:'PROMPT',action:'RECONCILE_WITHOUT_RESEND',outcome:observation.outcome==='RECONCILED'?'UNCERTAIN':observation.outcome,
      evidenceRefs:[evidenceRef],retryAllowed:false},correlation(command),key+':report');
  },
  async ackCommand(client,command,key){const c=await credential(client);await createMutation(c,'ack',key,{commandId:command.commandId,idempotencyKey:key});},
  async pollCleanup(client){
    const c=await credential(client);
    const [activeResult,historyResult]=await Promise.all([
      request('commands',{limit:10},c.token),request('commands',{limit:10,includeAcknowledged:true},c.token),
    ]);
    const active=array(activeResult.commands).map(object),activeIds=new Set(active.map(v=>v.commandId));
    const rows=new Map<string,Json>();for(const raw of [...array(historyResult.commands),...active]){const row=object(raw);rows.set(string(row.commandId),row);}
    const result:CleanupCommand[]=[];
    for(const row of rows.values()){
      if(row.kind!=='CLEANUP_CONVERSATION')continue;const payload=object(row.payload);
      if(!['DELETE','ARCHIVE'].includes(String(payload.operation))||payload.workflowId!==row.workflowId)continue;
      const operation=payload.operation as CleanupCommand['operation'];
      const s=await status(c,string(row.workflowId));
      const cleanup=array(s.cleanup??[]).map(object).find(v=>v.cleanupOperationId===payload.cleanupOperationId);
      // A missing status record is not proof that the provider conversation was
      // archived. Do not synthesize an ARCHIVED result from workflow completion.
      if(!cleanup||cleanup.operation!==operation||cleanup.conversationId!==payload.conversationId||cleanup.agentId!==payload.agentId)continue;
      const owned=array(s.ownedConversations).map(object).find(v=>v.conversationId===payload.conversationId&&v.agentId===payload.agentId);
      if(!owned||typeof owned.providerReference!=='string')continue;
      let url:string;try{url=exactConversation(owned.providerReference);}catch{continue;}
      const epoch=version(payload.ownershipEpoch);
      if(version(owned.ownershipEpoch)!==epoch||version(row.currentOwnershipEpoch)!==epoch)continue;
      const dispatchAllowed=activeIds.has(row.commandId as string)&&row.dispatchAllowed===true;
      result.push({commandId:string(row.commandId),workflowId:string(row.workflowId),cleanupOperationId:string(payload.cleanupOperationId),
        ownerClientId:c.clientId,agentId:string(payload.agentId),conversationId:string(payload.conversationId),ownershipEpoch:epoch,
        conversationUrl:url,operation,dispatchAllowed,stateVersion:version(s.version),serverState:string(cleanup.state),acknowledged:row.acknowledged===true});
    }
    return result;
  },
  async cleanupIntent(client,command,evidence,key){
    const c=await credential(client);const evidenceRef=await recordEvidence(c,command.workflowId,JSON.stringify({kind:'CLEANUP_INTENT',cleanupOperationId:command.cleanupOperationId,
      operation:command.operation,conversationId:command.conversationId,agentId:command.agentId,ownershipEpoch:command.ownershipEpoch,evidence}),key+':evidence');
    const result=await mutate(c,'cleanup_intent',key,{workflowId:command.workflowId,cleanupOperationId:command.cleanupOperationId,agentId:command.agentId,
      conversationId:command.conversationId,ownershipEpoch:command.ownershipEpoch,evidenceRef,idempotencyKey:key});
    if(result.dispatchAllowed!==true||result.operation!==command.operation)throw new Error('Server did not authorize this exact archive operation.');
  },
  async cleanupResult(client,command,result:CleanupOutcome,evidence,key){
    const c=await credential(client);const evidenceRef=await recordEvidence(c,command.workflowId,JSON.stringify({kind:'CLEANUP_RESULT',cleanupOperationId:command.cleanupOperationId,
      operation:command.operation,result,conversationId:command.conversationId,agentId:command.agentId,ownershipEpoch:command.ownershipEpoch,evidence}),key+':evidence');
    await sendMessage(c,command.workflowId,'CLEANUP_RESULT',{cleanupOperationId:command.cleanupOperationId,conversationId:command.conversationId,
      agentId:command.agentId,result,evidenceRef},{agentId:command.agentId,conversationId:command.conversationId,ownershipEpoch:command.ownershipEpoch},key);
  },
  async ackCleanup(client,command,key){const c=await credential(client);await createMutation(c,'ack',key,{commandId:command.commandId,idempotencyKey:key});},
};

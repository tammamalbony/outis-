import {browser} from 'wxt/browser';
import {v2InstallationKey} from './v2-workflow-client';
import type {ClientIdentity,WorkerServerPort,WorkflowView} from './v2-worker-port';
const base='http://127.0.0.1:8765/api/v2/';
const credentialKey='agentsync.v2.credential';
type Credential=ClientIdentity&{token:string};
type Json=Record<string,unknown>;
function object(value:unknown):Json{
  if(!value||typeof value!=='object'||Array.isArray(value))throw new Error('Invalid v2 server response.');
  return value as Json;
}
function string(value:unknown):string{
  if(typeof value!=='string'||!value.trim())throw new Error('Missing v2 server response field.');
  return value;
}
function version(value:unknown):number{
  if(typeof value!=='number'||!Number.isSafeInteger(value)||value<0)throw new Error('Invalid v2 state version.');
  return value;
}
async function restrictStorage(){
  // Extension content scripts must not be able to read independent credentials.
  const storage=browser.storage.local as typeof browser.storage.local&{
    setAccessLevel?: (settings:{accessLevel:'TRUSTED_CONTEXTS'})=>Promise<void>;
  };
  if(!storage.setAccessLevel)throw new Error('This Chrome version cannot restrict credential storage.');
  await storage.setAccessLevel({accessLevel:'TRUSTED_CONTEXTS'});
}
async function request(operation:string,body:Json,token?:string):Promise<Json>{
  const payload=JSON.stringify(body);
  if(new TextEncoder().encode(payload).length>300*1024)throw new Error('Request exceeds 300 KiB.');
  const response=await fetch(base+operation,{method:'POST',headers:{'Content-Type':'application/json',...(token?{Authorization:'Bearer '+token}:{})},body:payload,cache:'no-store',redirect:'error',signal:AbortSignal.timeout(15_000)});
  let result:Json;
  try{result=object(await response.json());}catch{throw new Error('AgentSync v2 returned invalid JSON (HTTP '+response.status+').');}
  if(!response.ok||result.ok!==true){
    const error=result.error&&typeof result.error==='object'?result.error as Json:{};
    // No arbitrary remote detail or enrollment code is echoed into logs.
    const code=typeof error.code==='string'&&/^[A-Z_]{1,60}$/.test(error.code)?error.code:'REQUEST_FAILED';
    throw new Error('AgentSync v2 '+operation+' failed: '+code+' (HTTP '+response.status+').');
  }
  return result;
}
async function credential(client?:ClientIdentity):Promise<Credential>{
  await restrictStorage();
  const saved=(await browser.storage.local.get(credentialKey))[credentialKey] as Credential|undefined;
  if(!saved?.token||!saved.clientId||!saved.installationId)throw new Error('Enroll this Chrome profile with an independent v2 enrollment code.');
  if(client&&(saved.clientId!==client.clientId||saved.installationId!==client.installationId))throw new Error('V2 client identity changed.');
  return saved;
}
let enrollment:Promise<ClientIdentity>|undefined;
export function enrollV2(code:string):Promise<ClientIdentity>{
  if(enrollment)return enrollment;
  enrollment=(async()=>{
    await restrictStorage();
    if(!code.trim()||code.length>200)throw new Error('Enter a valid one-time extension enrollment code.');
    const values=await browser.storage.local.get([credentialKey,v2InstallationKey]);
    if(values[credentialKey])throw new Error('This installation already has a v2 credential. Operator recovery is required to replace it.');
    const installationId=typeof values[v2InstallationKey]==='string'?values[v2InstallationKey]:crypto.randomUUID();
    await browser.storage.local.set({[v2InstallationKey]:installationId});
    const result=await request('register',{kind:'EXTENSION',installationId,code:code.trim()});
    const identity={clientId:string(result.clientId),installationId};
    // A lost enrollment acknowledgment is not retried automatically.
    await browser.storage.local.set({[credentialKey]:{...identity,token:string(result.token)}});
    return identity;
  })().finally(()=>{enrollment=undefined;});
  return enrollment;
}
async function unsupported():Promise<never>{
  throw new Error('Worker dispatch requires the server worker command, lease, record and message implementation; no browser action is authorized.');
}
/**
 * Bound only to the published operations implemented in Agent 1's current
 * foundation. No guessed worker wire format, reservation or lease semantics.
 */
export const v2HttpPort:WorkerServerPort={
  async register(installationId){
    const c=await credential();
    if(c.installationId!==installationId)throw new Error('V2 installation identity mismatch.');
    const result=await request('heartbeat',{},c.token);
    if(result.clientId!==c.clientId)throw new Error('V2 server client identity mismatch.');
    return {clientId:c.clientId,installationId:c.installationId};
  },
  async heartbeat(client){
    const c=await credential(client);
    const result=await request('heartbeat',{},c.token);
    if(result.clientId!==c.clientId)throw new Error('V2 heartbeat identity mismatch.');
  },
  async uploadTodo(client,input){
    const c=await credential(client);
    const result=await request('upload',{idempotencyKey:input.requestId,todo:{name:input.name,content:input.content},
      repository:input.repository,baseBranch:input.baseBranch,instructions:input.instructions,
      policy:{requirements:input.requirements,preferences:input.preferences,permissions:input.permissions,
        mergePolicy:input.mergePolicy,cleanupPolicy:input.cleanupPolicy}},c.token);
    return {workflowId:string(result.workflowId),duplicate:result.duplicate===true};
  },
  async listWorkflows(client){
    const c=await credential(client);
    const result=await request('workflows',{},c.token);
    if(!Array.isArray(result.workflows))throw new Error('Invalid v2 workflow list.');
    return result.workflows.map((value):WorkflowView=>{
      const w=object(value);
      return {workflowId:string(w.workflowId),name:typeof w.name==='string'?w.name:string(w.repository),
        state:string(w.state),stateVersion:version(w.version),
        ...(typeof w.activeTaskId==='string'?{activeTaskId:w.activeTaskId}:{}),
        ...(typeof w.taskCount==='number'?{taskCount:version(w.taskCount)}:{}),
        ...(typeof w.completedTaskCount==='number'?{completedTaskCount:version(w.completedTaskCount)}:{})};
    });
  },
  async poll(client){
    const c=await credential(client);
    const result=await request('commands',{limit:10},c.token);
    if(!Array.isArray(result.commands))throw new Error('Invalid v2 command list.');
    // Preserve any unbound commands server-side. Never ack or act on them.
    if(result.commands.length)await unsupported();
    return [];
  },
  authorize:unsupported,bindConversation:unsupported,recordSubmission:unsupported,
  storeResponse:unsupported,acceptResponse:unsupported,reportRecovery:unsupported,ackCommand:unsupported,
};

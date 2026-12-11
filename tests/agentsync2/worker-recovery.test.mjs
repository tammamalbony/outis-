// Simulated external UI failures against Agent 2's real WorkerExecutor.
 // Not a Chrome/provider live smoke, and not an HTTP/server authorization test.
import assert from 'node:assert/strict';
import test from 'node:test';
import { readFileSync } from 'node:fs';
import { stripTypeScriptTypes } from 'node:module';
import { runInNewContext } from 'node:vm';
import { WorkerExecutor, fingerprint } from '../../src/v2-worker-executor.ts';

const url = 'https://chatgpt.com/c/fixture-worker';
const client = {clientId:'client-1', installationId:'profile-1'};
const lease = '2099-01-01T00:00:00Z';

test('initialization can adopt one blank tab alongside a verified foreign draft',()=>{
  const source=readFileSync(new URL('../../src/v2-chrome-worker.ts',import.meta.url),'utf8');
  const start=source.indexOf('function selectInitializationTab(');
  const end=source.indexOf('export const v2ChromeWorkerPort',start);
  assert.ok(start>=0&&end>start);
  const home='https://chatgpt.com/';
  const select=runInNewContext(stripTypeScriptTypes(source.slice(start,end))+'\nselectInitializationTab',{home});
  const blank={tabId:2,url:home,state:'NEW',latestUserId:'',draft:false};
  const foreign=Object.freeze({...blank,tabId:1,draft:true,draftFingerprint:'prior-task'});
  const matching={...foreign,draftFingerprint:'current-task'};
  assert.equal(select([foreign,blank],1,'current-task'),blank);
  assert.equal(select([matching,blank],1,'current-task'),matching);
  assert.equal(select([foreign,blank,{...blank,tabId:3}],1,'current-task'),undefined);
  assert.equal(select([undefined,blank],1,'current-task'),undefined);
  assert.equal(select([foreign],1,'current-task'),undefined);
  assert.equal(foreign.draftFingerprint,'prior-task');
});

test('Chrome observes follow-up text from the nested bubble and keeps the outer turn identity',async()=>{
  const source=readFileSync(new URL('../../src/v2-chrome-worker.ts',import.meta.url),'utf8');
  const start=source.indexOf('async function pageOperation(');
  const end=source.indexOf('async function inspect(',start);
  assert.ok(start>=0&&end>start,'locate the isolated Chrome page operation');
  const observation=stripTypeScriptTypes(source.slice(start,end));
  const prompt='Coordinator reply for your report:\n\nReady for review.';
  const element=(attributes={},extra={})=>({
    dataset:{},getAttribute:name=>attributes[name]??null,hasAttribute:name=>name in attributes,
    querySelectorAll:()=>[],getClientRects:()=>[{}],closest:()=>null,...extra,
  });
  const bubble=element({'data-user-message-bubble':'true'},{innerText:prompt});
  const outer=element({'data-message-id':'follow-up-user'},{
    dataset:{messageAuthorRole:'user'},innerText:prompt+'\nCopy message',
    querySelectorAll:selector=>selector==='[data-user-message-bubble="true"]'?[bubble]:[],
  });
  const reply=element({'data-message-id':'follow-up-reply'},{
    dataset:{messageAuthorRole:'assistant'},innerText:'Existing reply',
  });
  const composer=element({},{isContentEditable:true,innerText:''});
  const voice=element({'aria-label':'Start voice'});
  const document={
    readyState:'complete',
    querySelector:()=>null,
    querySelectorAll:selector=>selector.startsWith('[data-message-author-role=')?[outer,reply]:
      selector.startsWith('[data-testid="prompt-textarea"]')?[composer]:selector==='button'?[voice]:[],
  };
  const pageOperation=runInNewContext(observation+'\npageOperation',{
    document,location:new URL(url),TextEncoder,crypto,HTMLTextAreaElement:class {},HTMLInputElement:class {},
  });
  const page=await pageOperation(url,null,lease);
  assert.equal(page.latestUser,prompt);
  assert.equal(page.latestUserId,'follow-up-user');
  assert.equal(page.reply,'Existing reply');
  assert.equal(page.replyId,'follow-up-reply');
  assert.equal(page.replyAfterUser,true);
  assert.equal(page.complete,true);

  outer.getAttribute=()=>null;
  const first=await pageOperation(url,null,lease);
  assert.equal(first.latestUserId,'user-text-'+await fingerprint(prompt));
  bubble.innerText='Another prompt at the same position.';
  const second=await pageOperation(url,null,lease);
  assert.equal(second.latestUserId,'user-text-'+await fingerprint(bubble.innerText));
  assert.notEqual(first.latestUserId,second.latestUserId);
  assert.equal(second.replyId,page.replyId);
});
const at = (seconds) => new Date(Date.UTC(2026,10,28,20,0,seconds)).toISOString();

async function fixture(chatAction) {
  const command = {
    workflowId:'workflow-1',taskId:'task-1',roundId:'round-1',agentId:'agent-1',
    executionId:'exec-1',promptId:'prompt-1',conversationId:'chat-1',ownershipEpoch:1,
    commandId:'command-1',ownerClientId:client.clientId,stateVersion:3,
    leaseExpiresAt:lease,agentSlot:'A1',stage:'C_WORK',prompt:'Synthetic task',
    promptFingerprint:await fingerprint('Synthetic task'),conversationUrl:url,
  };
  const data = new Map(), calls = [], recovery = [];
  let page = {tabId:1,url,state:'IDLE',draft:false,latestUser:'prior prompt',
    latestUserId:'u0',reply:'prior response',replyId:'r0',replyAfterUser:true,
    complete:true,observedAt:at(0)};
  let grant = {commandId:command.commandId,ownerClientId:client.clientId,
    ownershipEpoch:1,stateVersion:3,leaseExpiresAt:lease,maySubmit:true,mayObserve:true,
    conversationUrl:url};
  let submitError = false, storeError = false, ackError = false;
  const journal = {
    async get(id){return structuredClone(data.get(id));},
    async put(j){data.set(j.command.promptId,structuredClone(j));},
    async list(){return structuredClone([...data.values()]);},
  };
  const browser = {
    async prepare(){calls.push('prepare');return {tabId:1,url};},
    async observe(){calls.push('observe');return structuredClone(page);},
    async findSubmitted(){calls.push('findSubmitted');return structuredClone(page);},
    async submit(){
      calls.push('send');
      if(submitError)throw new Error('simulated lost Send acknowledgment');
    },
  };
  const server = {
    async authorize(){return structuredClone(grant);},
    chatAction,
    async recordSubmission(_client,_cmd,evidence){calls.push(evidence.state);},
    async reconcileSubmission(){calls.push('reconcile');},
    async reportRecovery(_client,_cmd,evidence){recovery.push(evidence);},
    async storeResponse(_client,_cmd,capture,key){
      calls.push('store:'+key);
      if(storeError){storeError=false;throw new Error('simulated lost store acknowledgment');}
      return {responseRef:'response-1',fingerprint:capture.fingerprint};
    },
    async acceptResponse(){calls.push('accept');},
    async ackCommand(){calls.push('ack');if(ackError){ackError=false;throw new Error('lost command ACK');}},
  };
  let executor = new WorkerExecutor(server,browser,journal,1000);
  return {command,calls,recovery,journal,
    step:()=>executor.step(client,command),
    restart:()=>{executor=new WorkerExecutor(server,browser,journal,1000);},
    setPage:x=>{page={...page,...x};},
    setGrant:x=>{grant={...grant,...x};},
    failSend:()=>{submitError=true;}, failStore:()=>{storeError=true;},failAck:()=>{ackError=true;},
    count:name=>calls.filter(x=>x===name).length,
    phase:async()=> (await journal.get(command.promptId))?.phase,
    response:(seconds=3)=>{page={...page,latestUser:command.prompt,latestUserId:'u1',
      state:'IDLE',reply:'complete reply',replyId:'r1',replyAfterUser:true,complete:true,observedAt:at(seconds)};},
  };
}

test('expired A0 instructions capture the existing rendered reply without sending',async()=>{
  const f=await fixture(async (_client,_command,_observation,key)=>{
    assert.match(key, /:capture-decision/);
    return 'CAPTURE_RESPONSE';
  });
  const prompt='AgentSync instructions\n\nWait for the task.';
  Object.assign(f.command,{agentSlot:'A0',stage:'B_INSTRUCTIONS',prompt,promptFingerprint:await fingerprint(prompt)});
  await f.journal.put({command:structuredClone(f.command),phase:'ATTEMPTED',tabId:1,url,baselineUserId:'u0'});
  Object.assign(f.command,{ownershipEpoch:2,observeOnly:true,serverPromptState:'RECONCILING'});
  f.setGrant({ownershipEpoch:2,maySubmit:false});
  f.response(2);
  f.setPage({latestUser:'AgentSync instructionsWait for the task.',draft:true,draftFingerprint:f.command.promptFingerprint});
  await f.step();
  assert.equal(f.count('send'),0);
  assert.equal(f.count('reconcile'),0);
  f.setPage({draft:false,draftFingerprint:undefined});
  await f.step();
  f.setPage({observedAt:at(4)});
  await f.step();
  assert.equal(await f.phase(),'ACCEPTED');
  assert.equal(f.count('reconcile'),1);
  assert.equal(f.count('accept'),1);
  assert.equal(f.count('send'),0);
});

test('worker instructions keep the assignment available until work begins',async()=>{
  const f=await fixture();
  f.command.stage='B_INSTRUCTIONS';
  await f.journal.put({command:structuredClone(f.command),phase:'CAPTURED',tabId:1,url,
    capture:{body:'ready',fingerprint:await fingerprint('ready'),capturedAt:at(2)}});
  await f.step();
  assert.equal(await f.phase(),'ACCEPTED');
  assert.equal(f.count('ack'),0,'Readiness must not acknowledge the worker assignment.');
  f.command.stage='C_WORK';f.command.promptId='prompt-work';
  await f.step();
  assert.equal((await f.journal.get('prompt-1')).phase,'ACKED','A server work stage settles the readiness journal.');
  assert.equal(f.count('ack'),0,'The assignment stays available during work.');
});

test('R01/R02: uncertain Send, Stop-only provisional evidence and restart never resend',async()=>{
  const f=await fixture();f.failSend();
  await f.step();
  assert.equal(await f.phase(),'ATTEMPTED');
  assert.equal(f.recovery.length,0,'A lost send acknowledgment must remain observable without prematurely fencing recovery.');
  assert.ok(f.calls.indexOf('INTENDED')<f.calls.indexOf('send'));
  f.restart();
  f.setPage({state:'GENERATING',observedAt:at(1)});
  await f.step();
  assert.equal(f.count('CONFIRMED'),0);
  f.response(3);await f.step();
  assert.equal(f.count('CONFIRMED'),0,'One idle response observation is not yet a stable confirmation.');
  f.response(5);await f.step();
  assert.equal(f.count('send'),1);
  assert.equal(f.count('CONFIRMED'),1);
  assert.equal(f.count('ack'),1);
  assert.equal(await f.phase(),'ACKED');
  await f.step();assert.equal(f.count('send'),1);
  assert.ok(f.recovery.every(x=>x.retryAllowed===false));
});

test('R03: incomplete/unstable replies cannot trigger store or accept',async()=>{
  const f=await fixture();await f.step();
  f.response(2);f.setPage({complete:false});await f.step();
  f.response(3);await f.step();
  f.setPage({reply:'changed reply',observedAt:at(5)});await f.step();
  assert.equal(f.count('accept'),0);
  f.setPage({observedAt:at(7)});await f.step();
  assert.equal(f.count('accept'),1);
  assert.equal(await f.phase(),'ACKED');
  assert.equal((await f.journal.get(f.command.promptId)).capture.body,'changed reply');
});

test('R03/R04: unexpected conversation after send is rejected without another send',async()=>{
  const f=await fixture();await f.step();f.response();
  f.setPage({url:'https://chatgpt.com/c/unrelated'});
  await assert.rejects(f.step(),/conversation/i);
  assert.equal(f.count('send'),1);
  assert.equal(f.count('accept'),0);
});

test('R05: unsent draft is preserved by never invoking submit',async()=>{
  const f=await fixture();f.setPage({draft:true});
  await f.step();
  assert.equal(f.count('send'),0);
  assert.equal(await f.phase(),'INTENDED');
  assert.ok(f.recovery.length);
  assert.equal(f.recovery[0].retryAllowed,false);
});

test('R06/R07: response-store or ACK interruption retries same key, never Send',async()=>{
  const f=await fixture();await f.step();f.response(2);await f.step();
  f.failStore();f.response(4);
  await assert.rejects(f.step(),/store acknowledgment/);
  assert.equal(await f.phase(),'CAPTURED');
  assert.equal(f.count('accept'),0);
  f.restart();f.failAck();
  await assert.rejects(f.step(),/command ACK/);
  assert.equal(await f.phase(),'ACCEPTED');
  assert.equal(f.count('accept'),1);
  f.restart();await f.step();
  assert.equal(f.count('send'),1);
  assert.equal(f.count('store:prompt-1:response'),2);
  assert.equal(f.count('ack'),2);
  assert.equal(await f.phase(),'ACKED');
  assert.ok(f.calls.indexOf('store:prompt-1:response')<f.calls.indexOf('accept'));
});

test('R08: blocked provider observation never produces success',async()=>{
  const f=await fixture();await f.step();f.response();
  f.setPage({state:'BLOCKED'});await f.step();
  assert.equal(f.count('send'),1);
  assert.equal(f.count('accept'),0);
  assert.ok(f.recovery.some(x=>/legitimate access/.test(x.evidence)&&!x.retryAllowed));
});

test('R11: stale owner/epoch rejected before browser operation',async()=>{
  for(const change of [{ownershipEpoch:2},{ownerClientId:'foreign'},{leaseExpiresAt:at(0)}]){
    const f=await fixture();f.setGrant(change);
    await assert.rejects(f.step(),/fence/i);
    assert.equal(f.count('prepare'),0);assert.equal(f.count('send'),0);
  }
});

test('10.7: pause blocks new send but permits monitoring in-flight response',async()=>{
  const f=await fixture();f.setGrant({maySubmit:false});
  await assert.rejects(f.step(),/fence/i);assert.equal(f.count('send'),0);
  f.setGrant({maySubmit:true});await f.step();
  f.setGrant({maySubmit:false,mayObserve:true});
  f.response(3);await f.step();f.response(5);await f.step();
  assert.equal(f.count('send'),1);assert.equal(f.count('ack'),1);
});

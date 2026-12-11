import type {ClientIdentity, PromptCommand, WorkerServerPort, RawCapture, ResponseReceipt, DispatchGrant, SubmissionEvidence} from './v2-worker-port';
export type WorkerPage = {
  tabId: number; url: string; state: 'NEW'|'IDLE'|'GENERATING'|'UNKNOWN'|'BLOCKED';
  draft: boolean; latestUser: string; latestUserId: string;
  draftFingerprint?: string; reply: string; replyId: string; replyAfterUser: boolean; complete: boolean;
  observedAt: string;
};
export interface WorkerBrowserPort {
  // A fresh tab must not be reused from unrelated browser history.
  prepare(command: PromptCommand): Promise<{tabId: number; url: string}>;
  recoverOpening?(command: PromptCommand): Promise<{tabId: number; url: string}|undefined>;
  findSubmitted?(command: PromptCommand): Promise<WorkerPage|undefined>;
  // Exactly one attempt; no automatic retry, navigation, reload or draft overwrite.
  submit(command: PromptCommand, tabId: number, expectedUrl: string): Promise<void>;
  prepareDraft(command: PromptCommand, tabId: number, expectedUrl: string): Promise<WorkerPage>;
  // Reopen only a verified saved URL. A missing provisional tab is never replaced.
  observe(command: PromptCommand, tabId: number, verifiedUrl?: string): Promise<WorkerPage>;
}
type Phase = 'PREPARED'|'OPENING'|'INTENDED'|'ATTEMPTED'|'CONFIRMED'|'CAPTURED'|'ACCEPTED'|'ACKED';
export interface WorkerJournal {
  command: PromptCommand;
  phase: Phase;
  tabId?: number;
  url?: string;
  baselineUserId?: string;
  intendedAt?: string;
  candidate?: {userId?: string; replyId: string; fingerprint: string; observedAt: string};
  submission?: SubmissionEvidence;
  capture?: RawCapture;
  receipt?: ResponseReceipt;
}
export interface JournalPort {
  get(promptId: string): Promise<WorkerJournal|undefined>;
  put(value: WorkerJournal): Promise<void>;
  list(): Promise<WorkerJournal[]>;
}
export async function fingerprint(body: string): Promise<string> {
  return Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(body))),
    value => value.toString(16).padStart(2,'0')).join('');
}
const home = 'https://chatgpt.com/';
export function exactConversation(raw: string): string {
  const match = /^https:\/\/chatgpt\.com\/c\/([A-Za-z0-9-]+)\/?$/.exec(raw);
  if (!match) throw new Error('Expected an exact verified ChatGPT conversation URL.');
  return home+'c/'+match[1];
}
function commandIdentity(c: PromptCommand): string {
  return JSON.stringify([c.commandId,c.workflowId,c.taskId,c.roundId,c.agentId,c.executionId,c.promptId,
    c.conversationId,c.agentSlot,c.stage,c.ownerClientId,c.ownershipEpoch,c.promptFingerprint,c.prompt,c.instructionVersion,c.blockerMessageId]);
}
function assertCommand(c: PromptCommand, client: ClientIdentity) {
  if (c.ownerClientId !== client.clientId || !/^A[0-5]$/.test(c.agentSlot) ||
      !['A_INITIALIZE','B_INSTRUCTIONS','C_WORK','D_FOLLOW_UP','E_FINISH'].includes(c.stage) ||
      !Number.isSafeInteger(c.ownershipEpoch) || c.ownershipEpoch < 1 ||
      !Number.isSafeInteger(c.stateVersion) || c.stateVersion < 0 ||
      ![c.commandId,c.workflowId,c.taskId,c.roundId,c.agentId,c.executionId,c.promptId,c.conversationId]
        .every(id=>typeof id==='string' && !!id.trim()) ||
      typeof c.prompt !== 'string' || !c.prompt.trim() || c.prompt.length>20_000 ||
      !/^[a-f0-9]{64}$/.test(c.promptFingerprint)) throw new Error('Invalid or foreign worker command.');
  if (c.stage!=='A_INITIALIZE' && !c.conversationUrl) throw new Error('Missing registered conversation.');
  if(c.blockerMessageId&&(c.stage!=='D_FOLLOW_UP'||c.continuationStage!=='D_FOLLOW_UP'))throw new Error('Invalid one-use worker continuation.');
  if(c.conversationUrl) exactConversation(c.conversationUrl);
}
function assertGrant(c: PromptCommand, grant: DispatchGrant, action: 'submit'|'observe') {
  if(grant.commandId!==c.commandId || grant.ownerClientId!==c.ownerClientId ||
     grant.ownershipEpoch!==c.ownershipEpoch || !Number.isSafeInteger(grant.stateVersion) ||
     grant.stateVersion<c.stateVersion || !(Date.parse(grant.leaseExpiresAt)>Date.now()) ||
     (action==='submit'?!grant.maySubmit:!grant.mayObserve)) throw new Error('Ownership, pause or lease fence rejected.');
  if(c.conversationUrl && (!grant.conversationUrl ||
      exactConversation(grant.conversationUrl)!==exactConversation(c.conversationUrl))) throw new Error('Conversation fence changed.');
}
const sameText = (a:string,b:string)=>a.replace(/\r\n/g,'\n')===b.replace(/\r\n/g,'\n');
/**
 * One bounded pass per command. The caller owns a single background runner.
 * Server controls dispatch, dependency success and cursor advancement.
 * The server persists a one-use CREATE_CHAT/SUBMIT_PROMPT decision before the
 * external action. The in-memory worker journal is only a runtime cache.
 */
export class WorkerExecutor {
  private busy = new Set<string>();
  constructor(private server:WorkerServerPort, private browser:WorkerBrowserPort,
    private journal:JournalPort, private stableMs=2500) {
    if(!Number.isFinite(stableMs)||stableMs<1000) throw new Error('Invalid response stability interval.');
  }
  async step(client:ClientIdentity,c:PromptCommand):Promise<void> {
    assertCommand(c,client);
    if(this.busy.has(c.conversationId)) return;
    this.busy.add(c.conversationId);
    try {
      if(await fingerprint(c.prompt)!==c.promptFingerprint) throw new Error('Prompt fingerprint mismatch.');
      let j=await this.journal.get(c.promptId);
      if(j?.url && c.conversationUrl && j.url!==home && exactConversation(c.conversationUrl)!==exactConversation(j.url))
        throw new Error('Conflicting provider URL on replay.');
      if(j && commandIdentity(j.command)!==commandIdentity(c)){
        const recoverInstructions=c.observeOnly&&c.stage==='B_INSTRUCTIONS'&&c.agentSlot==='A0'&&
          c.serverPromptState==='RECONCILING'&&j.phase!=='ACKED'&&j.command.ownershipEpoch<c.ownershipEpoch&&
          commandIdentity({...j.command,ownershipEpoch:c.ownershipEpoch})===commandIdentity(c);
        if(recoverInstructions){
          j={command:c,phase:'ATTEMPTED',url:c.conversationUrl,baselineUserId:j.baselineUserId};
        }else throw new Error('Conflicting prompt replay; do not operate chat.');
        await this.journal.put(j);
      }
      if(j?.phase==='ACKED') return;
      // A following server command proves that the prior structured transition
      // committed, even if the browser journal was interrupted before its ACK write.
      if(c.stage==='B_INSTRUCTIONS'||c.stage==='E_FINISH'||c.stage==='C_WORK'||c.stage==='D_FOLLOW_UP'){
        for(const prior of await this.journal.list()){
          const followsInit=prior.command.conversationId===c.conversationId&&
            (c.stage==='B_INSTRUCTIONS'&&prior.command.stage==='A_INITIALIZE'||
             (c.stage==='C_WORK'||c.stage==='D_FOLLOW_UP')&&prior.command.stage==='B_INSTRUCTIONS'&&prior.command.commandId===c.commandId);
          const followsWork=c.stage==='E_FINISH'&&prior.command.conversationId===c.conversationId&&prior.command.executionId===c.executionId&&
            (prior.command.stage==='C_WORK'||prior.command.stage==='D_FOLLOW_UP');
          if(!followsInit&&!followsWork||prior.phase==='ACKED')continue;
          if(followsWork)await this.server.ackCommand(client,prior.command,prior.command.commandId+':ack');
          prior.phase='ACKED';await this.journal.put(prior);
        }
      }
      const other=(await this.journal.list()).find(item=>item.command.conversationId===c.conversationId &&
        item.command.promptId!==c.promptId && item.phase!=='ACKED');
      if(other) throw new Error('Previous conversation command is unresolved.');
      const serverHasSendIntent=['SUBMISSION_PENDING','RECONCILING','SUBMITTED'].includes(c.serverPromptState??'');
      if(!j){j={command:c,phase:serverHasSendIntent?'ATTEMPTED':'PREPARED',url:c.conversationUrl};await this.journal.put(j);}
      if(serverHasSendIntent&&['PREPARED','OPENING','INTENDED'].includes(j.phase)){
        j.phase='ATTEMPTED';await this.journal.put(j);
      }
      // ChatGPT can collapse line breaks in a rendered instructions message.
      // Compare all other characters against the durable prompt in this recovery only.
      const matchesSentPrompt=(text:string)=>sameText(text,c.prompt)||(
        c.observeOnly&&c.agentSlot==='A0'&&c.stage==='B_INSTRUCTIONS'&&
        text.replace(/\r?\n/g,'')===c.prompt.replace(/\r?\n/g,''));
      const save=async()=>{await this.journal.put(j!);};
      const authorize=async(action:'submit'|'observe')=>{
        const g=await this.server.authorize(client,c,action);assertGrant(c,g,action);
        const unboundInitialization=action==='observe'&&!g.conversationUrl&&serverHasSendIntent&&
          c.stage==='A_INITIALIZE'&&j!.phase==='ATTEMPTED';
        if(!unboundInitialization&&j!.url&&j!.url!==home&&
          (!g.conversationUrl||exactConversation(g.conversationUrl)!==exactConversation(j!.url)))
          throw new Error('Server does not authorize the saved provider URL.');
        return g;
      };
      const report=async(reason:string)=>{
        await this.server.reportRecovery(client,c,{action:'RECONCILE_WITHOUT_RESEND',outcome:'UNCERTAIN',
          evidence:reason.slice(0,1000),retryAllowed:false},c.promptId+':recovery:'+await fingerprint(reason));
      };
      if(j.phase==='PREPARED'){
        await authorize('submit');
        const action=await this.server.chatAction(client,c,{chatPresent:c.stage!=='A_INITIALIZE'},c.promptId+':chat-open');
        if(action!=='FIND_CHAT'&&(c.stage!=='A_INITIALIZE'||action!=='CREATE_CHAT'))
          throw new Error('Server did not authorize the expected chat acquisition action.');
        // Persist local opening intent before creating or reopening the tab.
        if(!j.intendedAt){j.intendedAt=new Date().toISOString();await save();}
        j.phase='OPENING';await save();
        if(c.stage!=='A_INITIALIZE'||action==='CREATE_CHAT'){
          const target=await this.browser.prepare(c);
          j.tabId=target.tabId;j.url=target.url;
          j.phase='INTENDED';await save();
        }
      }
      if(j.phase==='OPENING'){
        await authorize('submit');
        const action=await this.server.chatAction(client,c,{chatPresent:false},c.promptId+':recover-opening');
        const target=action==='FIND_CHAT'?await this.browser.recoverOpening?.(c):undefined;
        if(!target){
          await report('The previously opened tab is not verifiable. No new chat was created.');return;
        }
        j.tabId=target.tabId;j.url=target.url;j.phase='INTENDED';await save();
      }
      if(j.phase==='INTENDED'){
        await authorize('submit');
        const page=await this.browser.observe(c,j.tabId!,j.url===home?undefined:j.url);
        j.tabId=page.tabId;await save();
        if((page.draft&&page.draftFingerprint!==c.promptFingerprint) || page.state!==(c.stage==='A_INITIALIZE'?'NEW':'IDLE') ||
          (c.stage==='A_INITIALIZE'?(page.url!==home||!!page.latestUserId):exactConversation(page.url)!==j.url)){
          await report('Conversation is not fresh/idle, has a draft, or has changed.');return;
        }
        if(sameText(page.latestUser,c.prompt)) {await report('Prompt is already present without recorded attempt; manual reconciliation required.');return;}
        const next=page.draft?'SUBMIT_PROMPT':await this.server.chatAction(client,c,{chatPresent:true,identityMatched:c.stage!=='A_INITIALIZE',freshChat:c.stage==='A_INITIALIZE',idle:true,
          composerEmpty:!page.draft,...(page.draftFingerprint?{draftFingerprint:page.draftFingerprint}:{})},c.promptId+':draft-decision');
        if(next==='PREPARE_DRAFT'){
          const draft=await this.browser.prepareDraft(c,j.tabId!,j.url!);
          if(!draft.draft||draft.draftFingerprint!==c.promptFingerprint)throw new Error('Exact draft readback failed; prompt was not submitted.');
        }else if(next!=='SUBMIT_PROMPT'){
          if(next==='RECONCILE_SUBMISSION') {await report('Server requested submission reconciliation; no send was attempted.');return;}
          throw new Error('Server did not authorize prompt preparation.');
        }
        const draft=await this.browser.observe(c,j.tabId!,j.url===home?undefined:j.url);
        if(!draft.draft||draft.draftFingerprint!==c.promptFingerprint)throw new Error('Exact draft readback failed; prompt was not submitted.');
        const send=await this.server.chatAction(client,c,{chatPresent:true,identityMatched:c.stage!=='A_INITIALIZE',freshChat:c.stage==='A_INITIALIZE',idle:true,draftFingerprint:draft.draftFingerprint},c.promptId+':send-decision');
        if(send!=='SUBMIT_PROMPT')throw new Error('Server did not authorize prompt submission.');
        await this.server.recordSubmission(client,c,{state:'INTENDED',observedAt:j.intendedAt??new Date().toISOString()},c.promptId+':intent');
        j.baselineUserId=page.latestUserId;
        // The server's INTENDED submission state is committed before any click;
        // a restart cannot obtain another SUBMIT_PROMPT authorization.
        j.phase='ATTEMPTED';await save();
        const grant=await authorize('submit');
        try {await this.browser.submit({...c,leaseExpiresAt:grant.leaseExpiresAt},j.tabId!,j.url!);}
        catch { /* The server barrier permits reconciliation only; never resend here. */ }
        return;
      }
      if(j.phase==='ATTEMPTED'||j.phase==='CONFIRMED'){
        await authorize('observe');
        const page=j.tabId===undefined
          ?await this.browser.findSubmitted?.(c)
          :await this.browser.observe(c,j.tabId,j.url===home?undefined:j.url);
        if(!page)return;
        j.tabId=page.tabId;
        if(!j.url)j.url=page.url;
        await save();
        const expectedUrl=j.url;
        if(!expectedUrl){await report('The saved conversation URL is missing; response monitoring remains blocked.');return;}
        const identityMatched=expectedUrl===home?page.url===home||/^https:\/\/chatgpt\.com\/c\/[A-Za-z0-9-]+\/?$/.test(page.url):exactConversation(page.url)===exactConversation(expectedUrl);
        if(!identityMatched){await report('Observed chat identity changed while waiting for the response.');return;}
        if(c.serverPromptState!=='RECONCILING'){
          const observation={identityMatched,
            ...(sameText(page.latestUser,c.prompt)?{lastPromptFingerprint:c.promptFingerprint}:{}),
            responseStable:page.complete&&page.state==='IDLE'};
          const next=await this.server.chatAction(client,c,observation,
            c.promptId+':wait-decision:'+await fingerprint(JSON.stringify(observation)));
          if(next==='RECONCILE_SUBMISSION'&&c.stage!=='B_INSTRUCTIONS')return;
          if(next!=='WAIT_RESPONSE'&&next!=='CAPTURE_RESPONSE'&&next!=='RECONCILE_SUBMISSION')
            throw new Error('Server did not authorize response monitoring.');
        }
        if(page.state==='BLOCKED'){await report('Provider blocked the conversation; legitimate access must be restored.');return;}
        if(!c.observeOnly&&c.stage==='B_INSTRUCTIONS'&&serverHasSendIntent&&c.serverPromptState!=='SUBMITTED'&&
          page.state==='IDLE'&&page.draftFingerprint===c.promptFingerprint&&page.complete&&page.replyAfterUser&&
          !sameText(page.latestUser,c.prompt)){
          const responseFingerprint=await fingerprint(page.reply);
          if(!j.candidate||j.candidate.replyId!==page.replyId||j.candidate.fingerprint!==responseFingerprint){
            j.candidate={replyId:page.replyId,fingerprint:responseFingerprint,observedAt:page.observedAt};
            await save();return;
          }
          if(Date.parse(page.observedAt)-Date.parse(j.candidate.observedAt)<this.stableMs)return;
          const retry=await this.server.chatAction(client,c,{chatPresent:true,identityMatched:true,idle:true,
            responseStable:true,draftFingerprint:c.promptFingerprint,lastPromptFingerprint:await fingerprint(page.latestUser),
            responseFingerprint},c.promptId+':verified-unsent-instructions');
          if(retry!=='SUBMIT_PROMPT')return;
          const grant=await authorize('submit');
          await this.server.recordSubmission(client,c,{state:'INTENDED',observedAt:page.observedAt},c.promptId+':instructions-retry-intent');
          j.baselineUserId=page.latestUserId;
          delete j.candidate;
          await save();
          try{await this.browser.submit({...c,leaseExpiresAt:grant.leaseExpiresAt},page.tabId,exactConversation(page.url));}
          catch(error){await report(error instanceof Error?error.message:'Authorized instructions send failed.');}
          return;
        }
        if(page.state!=='IDLE'||page.draft||!page.complete||!page.replyAfterUser||!page.replyId||!page.reply.trim()){
          if(j.candidate){delete j.candidate;await save();}
          return;
        }
        if(!matchesSentPrompt(page.latestUser)||!page.latestUserId||page.latestUserId===j.baselineUserId){
          const detail=c.observeOnly||c.agentSlot==='A0'&&c.stage==='D_FOLLOW_UP'
            ? ` (prompt matches: ${matchesSentPrompt(page.latestUser)}, message ID present: ${!!page.latestUserId}, previous message: ${page.latestUserId===j.baselineUserId}, rendered length: ${page.latestUser.length})`
            : '';
          await report('Latest user message does not prove the recorded prompt was submitted.'+detail);return;
        }
        const url=exactConversation(page.url);
        if(j.url!==home&&j.url!==url) throw new Error('Unexpected conversation navigation.');
        const hash=await fingerprint(page.reply);
        if(!j.candidate||j.candidate.userId!==page.latestUserId||j.candidate.replyId!==page.replyId||j.candidate.fingerprint!==hash){
          j.candidate={userId:page.latestUserId,replyId:page.replyId,fingerprint:hash,observedAt:page.observedAt};await save();return;
        }
        if(Date.parse(page.observedAt)-Date.parse(j.candidate.observedAt)<this.stableMs) return;
        if(j.phase==='ATTEMPTED'){
          if(c.stage==='A_INITIALIZE') await this.server.bindConversation(client,c,url,c.promptId+':bind');
          j.url=url;
          if(!j.submission){j.submission={state:'CONFIRMED',observedAt:page.observedAt,conversationUrl:url};await save();}
          if(c.serverPromptState==='RECONCILING'){
            if(!this.server.reconcileSubmission)throw new Error('Server reconciliation is unavailable.');
            await this.server.reconcileSubmission(client,c,{url,userId:page.latestUserId,replyId:page.replyId,responseFingerprint:hash});
          }else if(c.serverPromptState!=='SUBMITTED'){
            await this.server.recordSubmission(client,c,j.submission,c.promptId+':confirmed');
          }
          j.phase='CONFIRMED';await save();
        }
        j.capture={body:page.reply,fingerprint:hash,providerMessageId:page.replyId,capturedAt:page.observedAt};
        const captureAction=await this.server.chatAction(client,c,{identityMatched,idle:true,responseStable:true,
          lastPromptFingerprint:c.promptFingerprint,responseFingerprint:hash,providerMessageId:page.replyId},c.promptId+':capture-decision'+(c.observeOnly?':'+c.ownershipEpoch:''));
        if(captureAction!=='CAPTURE_RESPONSE')throw new Error('Server did not authorize response capture.');
        j.phase='CAPTURED';await save();
      }
      if(j.phase==='CAPTURED'){
        await authorize('observe');
        const responseKey=c.observeOnly?c.promptId+':recovered:'+c.ownershipEpoch:c.promptId;
        const receipt=await this.server.storeResponse(client,c,j.capture!,responseKey+':response');
        if(!receipt.responseRef||receipt.fingerprint!==j.capture!.fingerprint) throw new Error('Response receipt mismatch.');
        j.receipt=receipt;await save();
        await this.server.acceptResponse(client,c,receipt,responseKey+':accept');
        j.phase='ACCEPTED';await save();
      }
      if(j.phase==='ACCEPTED'){
        // Initialization, instructions, and work share the delivery command.
        // Acknowledge it only after the work response has been accepted.
        if(c.stage!=='A_INITIALIZE'&&c.stage!=='B_INSTRUCTIONS'){
          await this.server.ackCommand(client,c,c.commandId+':ack');
          j.phase='ACKED';await save();
        }
      }
    } finally {this.busy.delete(c.conversationId);}
  }
}

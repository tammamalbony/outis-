import {browser} from 'wxt/browser';
import type {Agent} from './core';
import type {ChatSnapshot} from './agent-bridge';
import {parseRequirements} from './parser';

const api='http://127.0.0.1:8765';
export const localMcpTokenKey='agentsync.localMcp.token.v1';
const installationKey = 'agentsync.localMcp.installation.v1';
const sentRepliesKey='agentsync.localMcp.sentChatReplies.v1';
const uploads=new Map<string,Promise<{itemId:number;duplicate:boolean}|undefined>>();

let installationRequest: Promise<string> | undefined;

export function localMcpInstallationId(): Promise<string> {
  installationRequest ??= (async () => {
    const stored = (await browser.storage.local.get(installationKey))[installationKey];
    if (typeof stored === 'string') return stored;
    const installation = crypto.randomUUID();
    await browser.storage.local.set({[installationKey]: installation});
    return installation;
  })().finally(() => { installationRequest = undefined; });
  return installationRequest;
}

let heartbeatRequest: Promise<void> | undefined;

export function sendLocalMcpHeartbeat(): Promise<void> {
  if (heartbeatRequest) return heartbeatRequest;
  heartbeatRequest = (async () => {
    const stored = await browser.storage.local.get(localMcpTokenKey);
    const token = stored[localMcpTokenKey];
    if (typeof token !== 'string' || !token) return;
    const installation = await localMcpInstallationId();
    const response = await fetch(api + '/api/extension/heartbeat', {
      method: 'POST',
      headers: {Authorization: 'Bearer ' + token, 'Content-Type': 'application/json'},
      body: JSON.stringify({installation_id: installation, version: browser.runtime.getManifest().version}),
      cache: 'no-store',
      signal: AbortSignal.timeout(4500),
    });
    if (!response.ok) throw new Error('AgentSync heartbeat returned HTTP ' + response.status);
    const {diagnostic_ids: ids} = await response.json() as {diagnostic_ids?: number[]};
    if (ids?.length) {
      const ack = await fetch(api + '/api/extension/ack', {
        method: 'POST',
        headers: {Authorization: 'Bearer ' + token, 'Content-Type': 'application/json'},
        body: JSON.stringify({ids}),
        signal: AbortSignal.timeout(4500),
      });
      if (!ack.ok) throw new Error('AgentSync diagnostic reply returned HTTP ' + ack.status);
    }
  })().finally(() => { heartbeatRequest = undefined; });
  return heartbeatRequest;
}

export async function uploadDesktopWorkflow(files: File[]) {
  if (!files.length) throw new Error('Choose one or more Markdown task files.');
  const stored = await browser.storage.local.get(localMcpTokenKey);
  const token = stored[localMcpTokenKey];
  if (typeof token !== 'string' || !token) {
    throw new Error('Pair this Chrome profile under Local MCP bridge before uploading.');
  }

  const uploaded = await Promise.all(files.map(async file => ({
    name: file.name, content: await file.text(),
  })));
  const parsed = uploaded.map(file => {
    try {
      return parseRequirements(file.content);
    } catch (error) {
      throw new Error(file.name + ': ' + (error instanceof Error ? error.message : String(error)));
    }
  });
  const {repository, baseBranch} = parsed[0].config;
  if (parsed.some(({config}) => config.repository !== repository || config.baseBranch !== baseBranch)) {
    throw new Error('All files in a batch must target the same repository and base branch.');
  }

  const tasks = parsed.flatMap(({features}, fileIndex) => features.map((feature, taskIndex) => ({
    id: `file-${fileIndex + 1}-task-${taskIndex + 1}`,
    prompt: feature.markdown,
  })));
  const encoded = new TextEncoder().encode(JSON.stringify(uploaded));
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', encoded));
  const batchId = Array.from(digest, byte => byte.toString(16).padStart(2, '0')).join('');
  const desktopChats = Object.fromEntries(Array.from({length: 6}, (_, agent) => [
    `A${agent}`, `AgentSync ${repository.slice(0, 120)} ${batchId.slice(0, 16)} A${agent}`,
  ]));
  const body = JSON.stringify({
    batch_id: batchId, files: uploaded, tasks, desktop_chats: desktopChats,
  });
  if (new TextEncoder().encode(body).length > 300 * 1024) {
    throw new Error('The batch exceeds the server upload limit of 300 KiB. Split it into smaller batches.');
  }
  const response = await fetch(api + '/api/extension/workflow/batches', {
    method: 'POST',
    headers: {Authorization: 'Bearer ' + token, 'Content-Type': 'application/json'},
    body,
    signal: AbortSignal.timeout(15000),
  });
  const result = await response.json();
  if (!response.ok) throw new Error(result.error || `Upload failed (HTTP ${response.status}).`);
  if (result.accepted !== true || result.batch_id !== batchId || result.task_count !== tasks.length) {
    throw new Error('The server did not confirm this batch. Retry with the same files and order.');
  }
  return {taskCount: tasks.length, desktopChats};
}

export async function storeCompletedChatReply(agent:Agent,snapshot:ChatSnapshot):Promise<{itemId:number;duplicate:boolean}|undefined>{
  if(snapshot.state!=='IDLE'||snapshot.latestRole!=='assistant'||!snapshot.latestMessageId||!snapshot.latestMessage.trim()||!agent.lastOrderId)return undefined;
  const dedupeName=`agentsync.chat-final.v1:${agent.id}:${snapshot.latestMessageId}`;
  const key=`${agent.id}:${snapshot.latestMessageId}`;
  const pending=uploads.get(key);
  if(pending)return pending;
  const operation=(async()=>{
    const stored=await browser.storage.local.get([localMcpTokenKey,sentRepliesKey]);
    const token=stored[localMcpTokenKey];
    if(typeof token!=='string'||!token)return undefined;
    const sent=(stored[sentRepliesKey]&&typeof stored[sentRepliesKey]==='object'?stored[sentRepliesKey]:{}) as Record<string,string>;
    if(sent[agent.id]===snapshot.latestMessageId)return undefined;
    const response=await fetch(`${api}/api/extension/items`,{
      method:'POST',
      headers:{'Authorization':`Bearer ${token}`,'Content-Type':'application/json'},
      body:JSON.stringify({kind:'data',name:dedupeName,payload:{schema:'agentsync.chat-final.v1',messageId:snapshot.latestMessageId,teamId:agent.teamId,agentId:agent.id,agentNumber:agent.number,chatName:agent.chatName??`A${agent.number} · ${agent.role}`,conversationUrl:snapshot.conversationUrl,executionId:agent.lastOrderId,role:snapshot.latestRole,state:snapshot.state,response:snapshot.latestMessage}}),
      signal:AbortSignal.timeout(10_000),
    });
    let result:{id?:number;duplicate?:boolean;error?:string}={};
    try{result=await response.json() as typeof result;}catch{}
    if(!response.ok){
      if(response.status===401)await browser.storage.local.remove(localMcpTokenKey);
      throw new Error(result.error||`Local MCP server returned HTTP ${response.status}.`);
    }
    if(typeof result.id!=='number')throw new Error('Local MCP server did not confirm that the reply was stored.');
    await browser.storage.local.set({[sentRepliesKey]:{...sent,[agent.id]:snapshot.latestMessageId}});
    return {itemId:result.id,duplicate:result.duplicate===true};
  })();
  uploads.set(key,operation);
  try{return await operation;}finally{uploads.delete(key);}
}

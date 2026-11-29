import {browser} from 'wxt/browser';
import {chooseConversationTab,matchesConversation} from './conversation-tabs';
import {loadTimingSettings} from './extension-settings';
import {db} from './database';
import {exactConversation,type WorkerBrowserPort,type WorkerPage} from './v2-worker-executor';
import type {PromptCommand} from './v2-worker-port';

const home='https://chatgpt.com/';
const sessionKey=(id:string)=>'agentsync.v2.provisional.'+id;
const wait=(ms:number)=>new Promise<void>(resolve=>setTimeout(resolve,ms));
type PageEvidence=Omit<WorkerPage,'tabId'>;

/**
 * Isolated page operation. It is serialized by chrome.scripting; keep every
 * helper inside this function. Unknown provider markup fails closed.
 * The submit branch performs one click only, and never clears an existing draft.
 */
async function pageOperation(expected:string, prompt:string|null, expiresAt:string):Promise<PageEvidence> {
  const canonical=()=>location.origin==='https://chatgpt.com'&&!location.search&&!location.hash
    ? location.origin+(location.pathname==='/'?'/':location.pathname.replace(/\/$/,'')) : '';
  const visible=(e:HTMLElement|null)=>!!e&&e.getClientRects().length>0;
  const enabled=(e:HTMLButtonElement)=>visible(e)&&!e.disabled&&e.getAttribute('aria-disabled')!=='true'&&!e.closest('[aria-disabled="true"]');
  const composer=()=>document.querySelector<HTMLElement>('[data-testid="prompt-textarea"],#prompt-textarea');
  const value=(e:HTMLElement|null)=>e instanceof HTMLTextAreaElement||e instanceof HTMLInputElement?e.value:e?.innerText??'';
  const messages=()=>Array.from(document.querySelectorAll<HTMLElement>('[data-message-author-role="user"],[data-message-author-role="assistant"]'))
    .filter(e=>!e.parentElement?.closest('[data-message-author-role="user"],[data-message-author-role="assistant"]'));
  const id=(e:HTMLElement|undefined)=>e?.getAttribute('data-message-id')||e?.getAttribute('data-dil-message-id')||'';
  const text=(e:HTMLElement|undefined)=>e?.innerText??'';
  const buttons=()=>Array.from(document.querySelectorAll<HTMLButtonElement>('button')).filter(enabled);
  const stop=()=>buttons().some(b=>b.dataset.testid==='stop-button'||/stop generating|stop streaming|cancel response/i.test(b.getAttribute('aria-label')||''));
  const voice=()=>buttons().some(b=>b.getAttribute('data-composer-voice-start')==='true'||/^start voice(?: mode)?$/i.test(b.getAttribute('aria-label')||''));
  const blocked=()=>Array.from(document.querySelectorAll<HTMLElement>('[role="alert"],[data-testid*="error" i],[data-testid*="toast" i]')).filter(visible)
    .some(e=>/error|limit|failed|try again|verify|captcha|sign in|account changed/i.test(e.innerText))||
    !!document.querySelector('iframe[src*="captcha"],[data-testid*="login" i]');
  const snapshot=():PageEvidence=>{
    const url=canonical();
    const nodes=messages();
    const user=nodes.filter(n=>n.dataset.messageAuthorRole==='user').at(-1);
    const reply=nodes.at(-1)?.dataset.messageAuthorRole==='assistant'?nodes.at(-1):undefined;
    const draft=!!value(composer()).trim();
    const state=blocked()?'BLOCKED':stop()?'GENERATING':
      document.readyState==='complete'&&visible(composer())&&!draft&&voice()?
      (url==='https://chatgpt.com/'&&!nodes.length?'NEW':/^https:\/\/chatgpt\.com\/c\/[A-Za-z0-9-]+$/.test(url)?'IDLE':'UNKNOWN'):'UNKNOWN';
    // Do not truncate. If too large, capture is blocked instead of persisting a partial reply.
    const latestUser=text(user),body=text(reply);
    const complete=state==='IDLE'&&!!id(user)&&!!id(reply)&&!!reply&&!!user&&
      nodes.indexOf(reply)>nodes.indexOf(user)&&new TextEncoder().encode(body).length<=250_000;
    return {url,state,draft,latestUser:latestUser.length<=40_000?latestUser:'',
      latestUserId:id(user),reply:complete?body:'',replyId:id(reply),
      replyAfterUser:!!reply&&!!user&&nodes.indexOf(reply)>nodes.indexOf(user),complete,observedAt:new Date().toISOString()};
  };
  if(prompt===null)return snapshot();
  const before=snapshot();
  if(canonical()!==expected||!(Date.parse(expiresAt)>Date.now())||
    before.state!==(expected==='https://chatgpt.com/'?'NEW':'IDLE')||before.draft||blocked())
    throw new Error('Conversation is not eligible for submission.');
  const input=composer();
  if(!input||!visible(input)||value(input).trim()||input.getAttribute('aria-disabled')==='true')
    throw new Error('Composer unavailable or has an existing draft.');
  input.focus();
  if(input instanceof HTMLTextAreaElement||input instanceof HTMLInputElement){
    const proto=input instanceof HTMLTextAreaElement?HTMLTextAreaElement.prototype:HTMLInputElement.prototype;
    Object.getOwnPropertyDescriptor(proto,'value')?.set?.call(input,prompt);
    input.dispatchEvent(new InputEvent('input',{bubbles:true,inputType:'insertText',data:prompt}));
    input.dispatchEvent(new Event('change',{bubbles:true}));
  }else if(input.isContentEditable){
    if(!document.execCommand('insertText',false,prompt))throw new Error('Could not insert prompt safely.');
  }else throw new Error('Unsupported composer.');
  const deadline=Math.min(Date.now()+4000,Date.parse(expiresAt));
  while(Date.now()<deadline){
    if(canonical()!==expected||blocked()||stop()||snapshot().latestUserId!==before.latestUserId||
      value(composer()).replace(/\r\n/g,'\n')!==prompt.replace(/\r\n/g,'\n'))
      throw new Error('Page, draft or message identity changed before Send.');
    const send=buttons().filter(b=>b.dataset.testid==='send-button'||/^send (?:prompt|message)$/i.test(b.getAttribute('aria-label')||''));
    if(send.length===1&&canonical()===expected&&Date.now()<deadline){
      send[0].click();
      return snapshot();
    }
    await new Promise<void>(resolve=>setTimeout(resolve,100));
  }
  throw new Error('Send button was not verified; draft preserved.');
}
async function inspect(tabId:number,expected:string,prompt:string|null,expiresAt:string):Promise<WorkerPage>{
  const result=await browser.scripting.executeScript({target:{tabId},func:pageOperation,args:[expected,prompt,expiresAt]});
  const page=result[0]?.result as PageEvidence|undefined;
  if(!page)throw new Error('No page evidence returned.');
  return {...page,tabId};
}
async function checkLegacy(url:string){
  if(await db.agents.where('chatUrl').equals(url).first())
    throw new Error('Conversation belongs to a legacy local AgentSync team; do not operate it through v2.');
}
async function requireAccess(){
  if(!await browser.permissions.contains({origins:['https://chatgpt.com/*']}))
    throw new Error('Grant ChatGPT access through extension settings first.');
}
async function openExact(url:string):Promise<number>{
  await checkLegacy(url);
  const existing=chooseConversationTab(await browser.tabs.query({url:'https://chatgpt.com/c/*'}),url);
  const tab=existing??await browser.tabs.create({url,active:false});
  if(tab.id===undefined||tab.incognito)throw new Error('Could not open owned conversation.');
  const timing=await loadTimingSettings(),deadline=Date.now()+timing.tabReadyTimeoutMs;
  while(Date.now()<deadline){
    const current=await browser.tabs.get(tab.id);
    if(current.pendingUrl||current.status!=='complete'){await wait(timing.pollIntervalMs);continue;}
    if(!matchesConversation(current,url))throw new Error('Owned conversation URL changed.');
    return tab.id;
  }
  throw new Error('Owned conversation did not load.');
}
export const v2ChromeWorkerPort:WorkerBrowserPort={
  async prepare(command){
    await requireAccess();
    if(command.stage!=='A_INITIALIZE'){
      const url=exactConversation(command.conversationUrl??'');
      return {tabId:await openExact(url),url};
    }
    if(command.conversationUrl)throw new Error('Initialization already has a registered URL; reconcile rather than create.');
    const tab=await browser.tabs.create({url:home,active:false});
    if(tab.id===undefined||tab.incognito)throw new Error('Could not create a new normal tab.');
    await browser.storage.session.set({[sessionKey(command.promptId)]:tab.id});
    const timing=await loadTimingSettings(),deadline=Date.now()+timing.tabReadyTimeoutMs;
    while(Date.now()<deadline){
      const current=await browser.tabs.get(tab.id);
      if(current.pendingUrl||current.status!=='complete'){await wait(timing.pollIntervalMs);continue;}
      if(current.url!==home||current.incognito)throw new Error('New chat tab changed before initialization.');
      const page=await inspect(tab.id,home,null,command.leaseExpiresAt);
      if(page.state==='NEW'&&!page.draft&&!page.latestUserId)return {tabId:tab.id,url:home};
      if(page.state==='BLOCKED'||page.draft)throw new Error('New chat has a draft or provider blocker.');
      await wait(timing.pollIntervalMs);
    }
    throw new Error('New chat did not become ready.');
  },
  async submit(command,tabId,expectedUrl){
    await requireAccess();
    const tab=await browser.tabs.get(tabId);
    if(tab.incognito||tab.pendingUrl||tab.url!==expectedUrl)throw new Error('Submission tab changed.');
    if(expectedUrl===home){
      const saved=await browser.storage.session.get(sessionKey(command.promptId));
      if(saved[sessionKey(command.promptId)]!==tabId)throw new Error('Provisional tab identity lost.');
    }else await checkLegacy(exactConversation(expectedUrl));
    await inspect(tabId,expectedUrl,command.prompt,command.leaseExpiresAt);
  },
  async observe(command,tabId,verifiedUrl){
    await requireAccess();
    if(verifiedUrl){
      const url=exactConversation(verifiedUrl);
      await checkLegacy(url);
      let current;
      try{current=await browser.tabs.get(tabId);}catch{/* closed tab */}
      if(current&&!matchesConversation(current,url))throw new Error('Saved tab changed; do not inspect a different chat.');
      if(!current)tabId=await openExact(url);
      const page=await inspect(tabId,url,null,command.leaseExpiresAt);
      if(exactConversation(page.url)!==url)throw new Error('Page evidence URL mismatch.');
      return page;
    }
    const saved=await browser.storage.session.get(sessionKey(command.promptId));
    if(saved[sessionKey(command.promptId)]!==tabId)throw new Error('Provisional tab identity lost; manual reconciliation required.');
    const tab=await browser.tabs.get(tabId);
    if(tab.incognito||tab.pendingUrl||!tab.url)throw new Error('Provisional tab is not ready.');
    if(tab.url!==home)await checkLegacy(exactConversation(tab.url));
    const page=await inspect(tabId,tab.url,null,command.leaseExpiresAt);
    if(page.url!==home&&page.latestUser!==command.prompt)throw new Error('Provisional conversation does not contain the exact initialization prompt.');
    return page;
  },
};

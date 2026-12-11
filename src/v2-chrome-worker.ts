import {browser} from 'wxt/browser';
import {chooseConversationTab,matchesConversation} from './conversation-tabs';
import {loadTimingSettings} from './extension-settings';
import {db} from './database';
import {exactConversation,type WorkerBrowserPort,type WorkerPage} from './v2-worker-executor';
import type {CleanupBrowserPort,CleanupCommand,PromptCommand} from './v2-worker-port';

const home='https://chatgpt.com/';
const sessionKey=(id:string)=>'agentsync.v2.provisional.'+id;
const wait=(ms:number)=>new Promise<void>(resolve=>setTimeout(resolve,ms));
type PageEvidence=Omit<WorkerPage,'tabId'>;

/**
 * Isolated page operation. It is serialized by chrome.scripting; keep every
 * helper inside this function. Unknown provider markup fails closed.
 * The submit branch performs one click only, and never clears an existing draft.
 */
async function pageOperation(expected:string, prompt:string|null, expiresAt:string, draftOnly = false, expectedDraft?:string|null):Promise<PageEvidence> {
  const canonical=()=>location.origin==='https://chatgpt.com'&&!location.search&&!location.hash
    ? location.origin+(location.pathname==='/'?'/':location.pathname.replace(/\/$/,'')) : '';
  const visible=(e:HTMLElement|null)=>!!e&&e.getClientRects().length>0;
  const enabled=(e:HTMLButtonElement)=>visible(e)&&!e.disabled&&e.getAttribute('aria-disabled')!=='true'&&!e.closest('[aria-disabled="true"]');
  const composer=()=>{
    const inputs=Array.from(document.querySelectorAll<HTMLElement>(
      '[data-testid="prompt-textarea"],#prompt-textarea,main [contenteditable="true"][role="textbox"],main textarea[aria-label^="Work with"]',
    )).filter(e=>visible(e)&&(e.isContentEditable||e instanceof HTMLTextAreaElement));
    return inputs.length===1?inputs[0]:null;
  };
  const value=(e:HTMLElement|null)=>e instanceof HTMLTextAreaElement||e instanceof HTMLInputElement?e.value:e?.innerText??'';
  const messageSelector='[data-message-author-role="user"],[data-message-author-role="assistant"],[data-user-message-bubble="true"],[data-dil-response]';
  const messages=()=>Array.from(document.querySelectorAll<HTMLElement>(messageSelector))
    .filter(e=>!e.parentElement?.closest(messageSelector));
  const role=(e:HTMLElement|undefined)=>e?.dataset.messageAuthorRole||
    (e?.hasAttribute('data-user-message-bubble')?'user':e?.hasAttribute('data-dil-response')?'assistant':'');
  const id=(e:HTMLElement|undefined,index:number)=>e?.getAttribute('data-message-id')||
    e?.getAttribute('data-dil-message-id')||(e?role(e)+'-turn-'+index:'');
  const text=(e:HTMLElement|undefined)=>{
    const body=(e?.innerText||e?.textContent||'').trim();
    if(role(e)!=='user')return body;
    const toggle=Array.from(e?.querySelectorAll<HTMLElement>('button,[role="button"]')??[])
      .flatMap(button=>[button.innerText,button.getAttribute('aria-label'),button.textContent])
      .map(label=>label?.trim()??'')
      .find(label=>/^Show (?:more|less)$/.test(label)&&body.endsWith('\n'+label));
    return toggle?body.slice(0,-toggle.length).trimEnd():body;
  };
  const buttons=()=>Array.from(document.querySelectorAll<HTMLButtonElement>('button')).filter(enabled);
  const sendReady=()=>buttons().some(b=>b.dataset.testid==='send-button'||/^send(?: (?:prompt|message))?$/i.test(b.getAttribute('aria-label')||b.title||b.innerText.trim()));
  const stop=()=>buttons().some(b=>b.dataset.testid==='stop-button'||/stop generating|stop streaming|cancel response/i.test(b.getAttribute('aria-label')||''));
  const voice=()=>buttons().some(b=>b.getAttribute('data-composer-voice-start')==='true'||/^start voice(?: mode)?$/i.test(b.getAttribute('aria-label')||b.title||b.innerText.trim()));
  const workMode=()=>buttons().some(b=>b.getAttribute('aria-pressed')==='true'&&
    /^work$/i.test(b.getAttribute('aria-label')||b.innerText.trim()));
  const blocked=()=>workMode()||Array.from(document.querySelectorAll<HTMLElement>('[role="alert"],[data-testid*="error" i],[data-testid*="toast" i]')).filter(visible)
    .some(e=>/error|limit|failed|try again|verify|captcha|sign in|account changed/i.test(e.innerText))||
    !!document.querySelector('iframe[src*="captcha"],[data-testid*="login" i]');
  const snapshot=():PageEvidence=>{
    const url=canonical();
    const nodes=messages();
    const user=nodes.filter(n=>role(n)==='user').at(-1);
    const reply=role(nodes.at(-1))==='assistant'?nodes.at(-1):undefined;
    const userId=user?id(user,nodes.indexOf(user)):'';
    const replyId=reply?id(reply,nodes.indexOf(reply)):'';
    const draft=!!value(composer()).trim();
    const state=blocked()?'BLOCKED':stop()?'GENERATING':
      document.readyState==='complete'&&visible(composer())&&(voice()||sendReady())?
      (url==='https://chatgpt.com/'&&!nodes.length?'NEW':/^https:\/\/chatgpt\.com\/c\/[A-Za-z0-9-]+$/.test(url)?'IDLE':'UNKNOWN'):'UNKNOWN';
    // Do not truncate. If too large, capture is blocked instead of persisting a partial reply.
    // The outer user turn can include controls and layout text. A single nested
    // message bubble belongs to that same turn and provides the message body.
    const bubbles=user?.querySelectorAll<HTMLElement>('[data-user-message-bubble="true"]');
    const latestUser=text(bubbles?.length===1?bubbles[0]:user),body=text(reply);
    const complete=state==='IDLE'&&!!userId&&!!replyId&&!!reply&&!!user&&
      nodes.indexOf(reply)>nodes.indexOf(user)&&new TextEncoder().encode(body).length<=250_000;
    return {url,state,draft,latestUser:latestUser.length<=40_000?latestUser:'',
      latestUserId:userId,reply:complete?body:'',replyId,
      replyAfterUser:!!reply&&!!user&&nodes.indexOf(reply)>nodes.indexOf(user),complete,observedAt:new Date().toISOString()};
  };
  const fingerprintText=async(text:string)=>Array.from(
    new Uint8Array(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(text))),v=>v.toString(16).padStart(2,'0')
  ).join('');
  const editorText=(text:string)=>text.replace(/\r\n/g,'\n').replace(/\n{2,}/g,'\n');
  const currentDraft=()=>value(composer());
  const draftMatches=(text:string)=>editorText(currentDraft())===editorText(text);
  if(prompt===null){
    const page=snapshot();
    // ChatGPT virtualizes turns, so an ordinal can refer to a different message
    // on the next read. Keep provider IDs, and bind the fallback to the full text.
    if (/^user-turn-\d+$/.test(page.latestUserId)&&page.latestUser)
      page.latestUserId='user-text-'+await fingerprintText(page.latestUser);
    if(!page.draft)return page;
    const verified=typeof expectedDraft==='string'&&draftMatches(expectedDraft)?expectedDraft:currentDraft();
    return {...page,draftFingerprint:await fingerprintText(verified)};
  }
  const before=snapshot();
  if(canonical()!==expected||!(Date.parse(expiresAt)>Date.now())||
    before.state!==(expected==='https://chatgpt.com/'?'NEW':'IDLE')||blocked()||
    before.draft&&!draftMatches(prompt))
    throw new Error('Conversation is not eligible for submission.');
  const input=composer();
  if(!input||!visible(input)||input.getAttribute('aria-disabled')==='true'||(before.draft&&!draftMatches(prompt))||(!before.draft&&value(input).trim()))
    throw new Error('Composer unavailable or has an existing draft.');
  if(!before.draft){
    input.focus();
    if(input instanceof HTMLTextAreaElement||input instanceof HTMLInputElement){
      const proto=input instanceof HTMLTextAreaElement?HTMLTextAreaElement.prototype:HTMLInputElement.prototype;
      Object.getOwnPropertyDescriptor(proto,'value')?.set?.call(input,prompt);
      input.dispatchEvent(new InputEvent('input',{bubbles:true,inputType:'insertText',data:prompt}));
      input.dispatchEvent(new Event('change',{bubbles:true}));
    }else if(input.isContentEditable){
      if(!document.execCommand('insertText',false,prompt))throw new Error('Could not insert prompt safely.');
    }else throw new Error('Unsupported composer.');
  }
  if(draftOnly){
    if(canonical()!==expected||!draftMatches(prompt))
      throw new Error('Could not verify the recovery draft.');
    return {...snapshot(),draftFingerprint:await fingerprintText(prompt)};
  }
  const deadline=Math.min(Date.now()+4000,Date.parse(expiresAt));
  while(Date.now()<deadline){
    if(canonical()!==expected||blocked()||stop()||snapshot().latestUserId!==before.latestUserId||
      !draftMatches(prompt))
      throw new Error('Page, draft or message identity changed before Send.');
    const send=buttons().filter(b=>b.dataset.testid==='send-button'||/^send(?: (?:prompt|message))?$/i.test(b.getAttribute('aria-label')||b.title||b.innerText.trim()));
    if(send.length===1&&canonical()===expected&&Date.now()<deadline){
      send[0].click();
      return snapshot();
    }
    await new Promise<void>(resolve=>setTimeout(resolve,100));
  }
  throw new Error('Send button was not verified; draft preserved.');
}
async function inspect(tabId:number,expected:string,prompt:string|null,expiresAt:string,draftOnly=false,expectedDraft?:string):Promise<WorkerPage>{
  const result=await browser.scripting.executeScript({target:{tabId},func:pageOperation,args:[expected,prompt,expiresAt,draftOnly,expectedDraft??null]});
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
async function cleanExactPage(tabId:number,expectedUrl:string,operation:'ARCHIVE'|'DELETE'):Promise<{result:'DELETED'|'ARCHIVED'|'PRESENT'|'UNCERTAIN';evidence:string}>{
  const result=await browser.scripting.executeScript({target:{tabId},func:async(expected:string,operation:string)=>{
    const canonical=()=>location.origin==='https://chatgpt.com'&&!location.search&&!location.hash
      ?location.origin+(location.pathname==='/'?'/':location.pathname.replace(/\/$/,'')):'';
    const visible=(e:Element|null)=>!!e&&e.getClientRects().length>0;
    const label=(e:Element)=>((e as HTMLElement).innerText||e.getAttribute('aria-label')||'').trim().replace(/\s+/g,' ');
    const enabled=(e:HTMLElement)=>visible(e)&&!(e as HTMLButtonElement).disabled&&e.getAttribute('aria-disabled')!=='true'&&!e.closest('[aria-disabled="true"]');
    const buttons=()=>Array.from(document.querySelectorAll<HTMLButtonElement>('button')).filter(enabled);
    const composer=()=>{
    const inputs=Array.from(document.querySelectorAll<HTMLElement>(
      '[data-testid="prompt-textarea"],#prompt-textarea,main [contenteditable="true"][role="textbox"],main textarea[aria-label^="Work with"]',
    )).filter(e=>visible(e)&&(e.isContentEditable||e instanceof HTMLTextAreaElement));
    return inputs.length===1?inputs[0]:null;
  };
    const value=(e:HTMLElement|null)=>e instanceof HTMLTextAreaElement||e instanceof HTMLInputElement?e.value:e?.innerText??'';
    const stopping=()=>buttons().some(b=>b.dataset.testid==='stop-button'||/stop generating|stop streaming|cancel response/i.test(b.getAttribute('aria-label')||''));
    const voice=()=>buttons().some(b=>b.getAttribute('data-composer-voice-start')==='true'||/^start voice(?: mode)?$/i.test(b.getAttribute('aria-label')||''));
    const identity=()=>canonical()===expected&&/^https:\/\/chatgpt\.com\/c\/[A-Za-z0-9-]+$/.test(canonical());
    const ready=()=>document.readyState==='complete'&&identity()&&visible(composer())&&!value(composer()).trim()&&voice()&&!stopping();
    const evidence=(state:string)=>JSON.stringify({state,conversationUrl:expected,observedUrl:canonical(),observedAt:new Date().toISOString(),idle:ready()});
    if(!identity())return {result:'UNCERTAIN' as const,evidence:evidence('conversation-url-mismatch')};
    if(!ready())return {result:'PRESENT' as const,evidence:evidence('conversation-present-but-not-idle')};
    const candidates=buttons().filter(b=>b.getAttribute('aria-label')==='Chat actions'&&b.getAttribute('aria-haspopup')==='menu'&&
      !(b.getAttribute('aria-controls')||'').startsWith('--native-popover-'));
    const menuButton=candidates.find(b=>(b.getAttribute('aria-controls')||'').startsWith('radix-'))||candidates.find(b=>!b.getAttribute('aria-controls'));
    if(candidates.length!==1||!menuButton)return {result:'PRESENT' as const,evidence:evidence('archive-menu-unavailable-or-ambiguous')};
    if(menuButton.getAttribute('aria-expanded')!=='true')menuButton.click();
    const deadline=Date.now()+4000;let menuItems:HTMLElement[]=[];
    while(Date.now()<deadline){
      const controlled=menuButton.getAttribute('aria-controls');const linked=controlled?document.getElementById(controlled):null;
      const visibleMenus=Array.from(document.querySelectorAll<HTMLElement>('[role="menu"]')).filter(visible);
      const menu=linked?.matches('[role="menu"]')&&visible(linked)?linked:visibleMenus.length===1?visibleMenus[0]:null;
      menuItems=menu?Array.from(menu.querySelectorAll<HTMLElement>('[role="menuitem"]')).filter(visible):[];
      if(menuItems.length)break;await new Promise<void>(resolve=>setTimeout(resolve,100));
    }
    if(!identity()||!ready())return {result:'PRESENT' as const,evidence:evidence('conversation-changed-or-became-active-before-archive')};
    if(operation==='DELETE'){
      const items=menuItems.filter(item=>/^delete(?: chat| conversation)?$/i.test(label(item))&&enabled(item));
      if(items.length!==1)return {result:'PRESENT' as const,evidence:evidence('unique-delete-action-unavailable')};
      items[0].click();
      const confirmDeadline=Date.now()+4000;
      while(Date.now()<confirmDeadline){
        if(!identity()||stopping())return {result:'UNCERTAIN' as const,evidence:evidence('chat-changed-before-delete-confirmation')};
        const dialogs=Array.from(document.querySelectorAll<HTMLElement>('[role="dialog"],[role="alertdialog"]')).filter(visible);
        if(dialogs.length===1&&/^delete (?:chat|conversation)/i.test(label(dialogs[0]))){
          const confirm=Array.from(dialogs[0].querySelectorAll<HTMLButtonElement>('button'))
            .filter(button=>enabled(button)&&/^delete(?: chat| conversation)?$/i.test(label(button)));
          if(confirm.length===1){
            const notices=()=>Array.from(document.querySelectorAll<HTMLElement>('[role="status"],[role="alert"]')).filter(visible).map(label).join(' ');
            const previousNotices=notices();
            confirm[0].click();
            const resultDeadline=Date.now()+5000;
            while(Date.now()<resultDeadline){
              const observedNotice=notices();
              if(observedNotice!==previousNotices&&/\bdeleted\b.{0,40}\b(chat|conversation)\b|\b(chat|conversation)\b.{0,40}\bdeleted\b/i.test(observedNotice))
                return {result:'DELETED' as const,evidence:evidence('provider-delete-confirmation')};
              if(canonical()==='https://chatgpt.com/'&&!dialogs[0].isConnected)
                return {result:'DELETED' as const,evidence:evidence('confirmed-delete-returned-to-new-chat')};
              await new Promise<void>(resolve=>setTimeout(resolve,100));
            }
            return {result:'UNCERTAIN' as const,evidence:evidence('delete-result-unverified')};
          }
        }
        await new Promise<void>(resolve=>setTimeout(resolve,100));
      }
      return {result:'UNCERTAIN' as const,evidence:evidence('delete-confirmation-unverified')};
    }
    const unarchive=menuItems.filter(item=>/^unarchive(?: chat| conversation)?$/i.test(label(item)));
    if(unarchive.length===1)return {result:'ARCHIVED' as const,evidence:evidence('provider-menu-shows-unarchive')};
    const archive=menuItems.filter(item=>/^archive(?: chat| conversation)?$/i.test(label(item)));
    if(archive.length!==1||!enabled(archive[0]))return {result:'PRESENT' as const,evidence:evidence('unique-archive-action-unavailable')};
    // One click only. Persisted server intent and local journal must already exist.
    archive[0].click();
    const postDeadline=Date.now()+5000;
    while(Date.now()<postDeadline){
      const notices=Array.from(document.querySelectorAll<HTMLElement>('[role="status"],[role="alert"]')).filter(visible).map(label).join(' ');
      if(/\barchived\b.{0,50}\b(chat|conversation)\b|\b(chat|conversation)\b.{0,50}\barchived\b/i.test(notices))
        return {result:'ARCHIVED' as const,evidence:JSON.stringify({state:'archive-confirmation-notice',url:canonical(),notice:notices.slice(0,300),observedAt:new Date().toISOString()})};
      if(canonical()==='https://chatgpt.com/')return {result:'ARCHIVED' as const,evidence:evidence('returned-to-new-chat-after-archive')};
      if(!identity())return {result:'UNCERTAIN' as const,evidence:evidence('conversation-changed-after-archive-click')};
      await new Promise<void>(resolve=>setTimeout(resolve,100));
    }
    return {result:'UNCERTAIN' as const,evidence:evidence('archive-clicked-without-verifiable-final-state')};
  },args:[expectedUrl,operation]});
  const value=result[0]?.result as {result?:unknown;evidence?:unknown}|undefined;
  if(!value||!['DELETED','ARCHIVED','PRESENT','UNCERTAIN'].includes(String(value.result))||typeof value.evidence!=='string')
    throw new Error('ChatGPT archive result could not be verified.');
  return {result:value.result as 'DELETED'|'ARCHIVED'|'PRESENT'|'UNCERTAIN',evidence:value.evidence};
}
export async function openChatRecoveryDraft(prompt:string):Promise<void>{
  await requireAccess();
  const tab=await browser.tabs.create({url:home});
  const tabId=tab.id;
  if(tabId===undefined||tab.incognito)throw new Error('Could not open a normal recovery tab.');
  const timing=await loadTimingSettings(),deadline=Date.now()+timing.tabReadyTimeoutMs;
  while(Date.now()<deadline){
    const current=await browser.tabs.get(tabId);
    if(current.status!=='complete'||current.pendingUrl){await wait(timing.pollIntervalMs);continue;}
    if(current.url!==home||current.incognito)throw new Error('Recovery tab changed.');
    const state=await inspect(tabId,home,null,'');
    if(state.state==='BLOCKED'||state.draft)throw new Error('Recovery tab is blocked or has a draft.');
    if(state.state==='NEW'){
      await browser.scripting.executeScript({target:{tabId},func:pageOperation,
        args:[home,prompt,new Date(deadline).toISOString(),true]});
      return;
    }
    await wait(timing.pollIntervalMs);
  }
  throw new Error('A fresh ChatGPT composer was not available. Use Copy recovery instead.');
}

export async function observeOpenSupervisorChat(rawUrl:string):Promise<WorkerPage|undefined>{
  await requireAccess();
  const url=exactConversation(rawUrl);
  await checkLegacy(url);
  const tab=chooseConversationTab(await browser.tabs.query({url:'https://chatgpt.com/c/*'}),url);
  if(tab?.id===undefined||tab.incognito||tab.pendingUrl)return;
  const page=await inspect(tab.id,url,null,'');
  return page.url===url?page:undefined;
}

function selectInitializationTab(pages:(WorkerPage|undefined)[],saved:number|undefined,fingerprint:string):WorkerPage|undefined {
  const fresh=pages.filter((page):page is WorkerPage=>page?.url===home&&page.state==='NEW'&&!page.latestUserId);
  const ownDrafts=fresh.filter(page=>page.draft&&page.draftFingerprint===fingerprint);
  const savedPage=fresh.find(page=>page.tabId===saved);
  if(savedPage&&(!savedPage.draft||savedPage.draftFingerprint===fingerprint))return savedPage;
  if(ownDrafts.length===1)return ownDrafts[0];
  if(ownDrafts.length>1)return;
  // A verified foreign draft in a provisional tab does not prevent the same
  // command from taking a separate blank tab. An unreadable provisional tab
  // remains ambiguous until it can be observed again.
  if(pages.some(page=>!page)||saved!==undefined&&
     (!savedPage?.draftFingerprint||savedPage.draftFingerprint===fingerprint))return;
  const blank=fresh.filter(page=>!page.draft);
  return blank.length===1?blank[0]:undefined;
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
  async recoverOpening(command){
    if(command.stage!=='A_INITIALIZE'||command.conversationUrl)return;
    await requireAccess();
    const storage=await browser.storage.session.get();
    const saved=storage[sessionKey(command.promptId)];
    const claimed=new Set(Object.entries(storage).filter(([key])=>key.startsWith(sessionKey(''))).map(([,id])=>id));
    const candidates=(await browser.tabs.query({url:home})).filter(tab=>
      tab.id!==undefined&&tab.url===home&&!tab.pendingUrl&&!tab.incognito&&
      (tab.id===saved||!claimed.has(tab.id))
    );
    const pages=await Promise.all(candidates.map(async tab=>{
      // Chrome may discard a background tab. Never reload a draft tab as part
      // of recovery. Only consider tabs whose current composer can be read.
      if(tab.discarded||tab.status!=='complete')return;
      try{return await inspect(tab.id!,home,null,command.leaseExpiresAt,false,command.prompt);}
      catch{return;}
    }));
    const selected=selectInitializationTab(pages,saved,command.promptFingerprint);
    if(!selected)return;
    await browser.storage.session.set({[sessionKey(command.promptId)]:selected.tabId});
    return {tabId:selected.tabId,url:home};
  },
  async findSubmitted(command){
    await requireAccess();
    const matchesPrompt=(page:WorkerPage)=>page.latestUserId&&
      page.latestUser.replace(/\r\n/g,'\n').trim()===command.prompt.replace(/\r\n/g,'\n').trim();
    if(command.conversationUrl){
      const url=exactConversation(command.conversationUrl);
      const page=await inspect(await openExact(url),url,null,command.leaseExpiresAt,false,command.prompt);
      return page.url===url?page:undefined;
    }
    const matches=new Map<string,WorkerPage>();
    for(const tab of await browser.tabs.query({url:'https://chatgpt.com/c/*'})){
      if(tab.id===undefined||tab.incognito||tab.pendingUrl||tab.status!=='complete'||!tab.url)continue;
      try{
        const url=exactConversation(tab.url);
        await checkLegacy(url);
        const page=await inspect(tab.id,url,null,command.leaseExpiresAt);
        if(page.url===url&&matchesPrompt(page))matches.set(url,page);
      }catch{ /* Unreadable or unrelated tabs cannot prove submission. */ }
    }
    if(matches.size===1)return matches.values().next().value;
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
  async prepareDraft(command,tabId,expectedUrl){
    await requireAccess();
    const tab=await browser.tabs.get(tabId);
    if(tab.incognito||tab.pendingUrl||tab.url!==expectedUrl)throw new Error('Draft tab changed.');
    return inspect(tabId,expectedUrl,command.prompt,command.leaseExpiresAt,true);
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
      const page=await inspect(tabId,url,null,command.leaseExpiresAt,false,command.prompt);
      if(exactConversation(page.url)!==url)throw new Error('Page evidence URL mismatch.');
      return page;
    }
    const saved=await browser.storage.session.get(sessionKey(command.promptId));
    const provisional=saved[sessionKey(command.promptId)];
    if(provisional!==undefined&&provisional!==tabId)throw new Error('Provisional tab identity changed.');
    const tab=await browser.tabs.get(tabId);
    if(tab.incognito||tab.pendingUrl||!tab.url)throw new Error('Provisional tab is not ready.');
    if(tab.url!==home)await checkLegacy(exactConversation(tab.url));
    const page=await inspect(tabId,tab.url,null,command.leaseExpiresAt,false,command.prompt);
    if(page.url!==home&&page.latestUser!==command.prompt)throw new Error('Provisional conversation does not contain the exact initialization prompt.');
    if(provisional===undefined){
      if(page.url===home&&(page.state!=='NEW'||page.latestUserId||page.draftFingerprint!==command.promptFingerprint))
        throw new Error('The saved provisional tab cannot be verified after reload.');
      await browser.storage.session.set({[sessionKey(command.promptId)]:tabId});
    }
    return page;
  },
};
export const v2ChromeCleanupPort:CleanupBrowserPort={
  async inspect(command:CleanupCommand){
    await requireAccess();const url=exactConversation(command.conversationUrl);const tabId=await openExact(url);
    const page=await inspect(tabId,url,null,new Date(Date.now()+30_000).toISOString());
    if(exactConversation(page.url)!==url)return {state:'UNCERTAIN',tabId,conversationUrl:page.url,evidence:'Opened tab did not retain the exact authorized conversation URL.'};
    if(page.state==='IDLE'&&!page.draft)return {state:'READY',tabId,conversationUrl:url,evidence:JSON.stringify({state:'IDLE',url,observedAt:page.observedAt})};
    if(page.state==='GENERATING'||page.state==='IDLE'||page.draft)
      return {state:'PRESENT',tabId,conversationUrl:url,evidence:JSON.stringify({state:page.state,draft:page.draft,url,observedAt:page.observedAt})};
    return {state:'UNCERTAIN',tabId,conversationUrl:url,evidence:JSON.stringify({state:page.state,url,observedAt:page.observedAt})};
  },
  async archive(command,tabId){
    await requireAccess();const url=exactConversation(command.conversationUrl);const tab=await browser.tabs.get(tabId);
    if(tab.incognito||tab.pendingUrl||!matchesConversation(tab,url))return {result:'UNCERTAIN',evidence:'Authorized tab identity changed before archive.'};
    await checkLegacy(url);
    return cleanExactPage(tabId,url,command.operation);
  },
};

import {browser} from 'wxt/browser';
import {ExtensionWorkflowClient} from '../src/v2-workflow-client';
import {v2HttpPort} from '../src/v2-http-port';
import {localMcpTokenKey,sendLocalMcpHeartbeat} from '../src/local-mcp-client';

const workflowClient=new ExtensionWorkflowClient(v2HttpPort);
let synchronizePromise:Promise<void>|undefined;

function synchronizeServerCommands():Promise<void>{
  if(synchronizePromise)return synchronizePromise;
  synchronizePromise=workflowClient.synchronize().finally(()=>{synchronizePromise=undefined;});
  return synchronizePromise;
}

export default defineBackground(()=>{
  const heartbeatAlarm='agentsync-server-command-heartbeat';
  const connect=()=>{
    // Both connections are outbound and authenticated by their own installation credentials.
    // The local MCP path remains available for diagnostics; workflow dispatch uses v2 only.
    void sendLocalMcpHeartbeat().catch(()=>{});
    void synchronizeServerCommands().catch(()=>{});
  };
  const ensureAlarm=async()=>{
    if(!(await browser.alarms.get(heartbeatAlarm)))
      await browser.alarms.create(heartbeatAlarm,{periodInMinutes:0.5});
  };
  browser.alarms.onAlarm.addListener(alarm=>{if(alarm.name===heartbeatAlarm)connect();});
  browser.runtime.onStartup.addListener(connect);
  browser.runtime.onInstalled.addListener(connect);
  browser.storage.onChanged.addListener((changes,area)=>{
    if(area==='local'&&changes[localMcpTokenKey]?.newValue)connect();
  });
  let tabRefresh:ReturnType<typeof setTimeout>|undefined;
  const reportAfterTabChange=()=>{
    if(tabRefresh)clearTimeout(tabRefresh);
    tabRefresh=setTimeout(()=>{void synchronizeServerCommands().catch(()=>{});},250);
  };
  browser.tabs.onActivated.addListener(reportAfterTabChange);
  browser.tabs.onUpdated.addListener((_tabId,change,tab)=>{
    if(change.status==='complete'&&tab.url?.startsWith('https://chatgpt.com/'))reportAfterTabChange();
  });
  browser.windows.onFocusChanged.addListener(reportAfterTabChange);
  browser.runtime.onMessage.addListener((message,sender)=>{
    if(sender.id!==browser.runtime.id||!message||typeof message!=='object'||
      (message as {type?:unknown}).type!=='AGENTSYNC_SERVER_SYNC')return;
    return synchronizeServerCommands().then(()=>({ok:true}),()=>({ok:false}));
  });
  void ensureAlarm().catch(()=>{});
  void browser.sidePanel.setPanelBehavior({openPanelOnActionClick:true}).catch(()=>{});
  connect();
});

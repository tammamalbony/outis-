import {useEffect,useState} from 'react';
import {browser} from 'wxt/browser';
import GuideTab from './GuideTab';
import PermissionsTab from './PermissionsTab';
import LocalMcpPanel from './LocalMcpPanel';
import ChatGPTTestWizard from './ChatGPTTestWizard';

type Tab='guide'|'chatgpt'|'bridge'|'permissions';
const themeKey='agentsync.appearance.v1';

export default function App(){
  const [activeTab,setActiveTab]=useState<Tab>('guide');
  const [theme,setTheme]=useState<'dark'|'light'>(()=>window.localStorage.getItem(themeKey)==='light'?'light':'dark');
  const [permissionError,setPermissionError]=useState('');
  useEffect(()=>{
    const sync=()=>{void browser.runtime.sendMessage({type:'AGENTSYNC_SERVER_SYNC'}).catch(()=>{});};
    sync();
    const timer=window.setInterval(sync,2500);
    return ()=>window.clearInterval(timer);
  },[]);
  return <main data-theme={theme}>
    <header className="brand-header">
      <div className="brand-lockup"><img src="/agentsync-icons/agentsync-128.png" alt=""/><div>
        <p className="eyebrow">SERVER CONTROLLED</p><h1>AgentSync <span>0.2</span></h1>
        <p>Chrome executes server-issued chat actions.</p>
      </div></div>
      <button className="theme-toggle" type="button" aria-label={`Switch to ${theme==='dark'?'light':'dark'} theme`}
        onClick={()=>setTheme(current=>{const next=current==='dark'?'light':'dark';window.localStorage.setItem(themeKey,next);return next;})}>
        {theme==='dark'?'☼':'◐'} <span>{theme==='dark'?'Light':'Dark'} mode</span>
      </button>
    </header>
    <nav className="app-tabs" role="tablist" aria-label="AgentSync tools">
      {([['guide','?','Server workflow'],['chatgpt','✧','ChatGPT test'],['bridge','⌘','Local MCP bridge'],['permissions','◇','Chat permissions']] as const).map(([id,icon,label])=><button
        key={id} type="button" role="tab" id={`tab-${id}`} aria-label={label} title={label} data-tooltip={label}
        aria-selected={activeTab===id} aria-controls={`panel-${id}`} onClick={()=>setActiveTab(id)}><span aria-hidden="true">{icon}</span>
      </button>)}
    </nav>
    {activeTab==='guide'?<section role="tabpanel" id="panel-guide" aria-labelledby="tab-guide"><GuideTab/></section>:
      activeTab==='chatgpt'?<section role="tabpanel" id="panel-chatgpt" aria-labelledby="tab-chatgpt"><ChatGPTTestWizard/></section>:
      activeTab==='bridge'?<section role="tabpanel" id="panel-bridge" aria-labelledby="tab-bridge"><LocalMcpPanel/></section>:
      <section role="tabpanel" id="panel-permissions" aria-labelledby="tab-permissions"><PermissionsTab onError={setPermissionError}/>
        {permissionError&&<p role="alert" className="error">{permissionError}</p>}
      </section>}
  </main>;
}

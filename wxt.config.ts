import { defineConfig } from 'wxt';
const icons = {
  16: "agentsync-icons/agentsync-16.png",
  32: "agentsync-icons/agentsync-32.png",
  48: "agentsync-icons/agentsync-48.png",
  128: "agentsync-icons/agentsync-128.png",
};
export default defineConfig({
  modules: ['@wxt-dev/module-react'],
  manifest: { name: 'AgentSync', icons, description: 'Local multi-agent development coordinator with a Local MCP Test bridge', permissions: ['sidePanel','scripting','activeTab','storage','alarms'], optional_permissions: ['clipboardWrite'], host_permissions: ['http://127.0.0.1:8765/*'], optional_host_permissions: ['https://api.github.com/*','https://chatgpt.com/*'], action: { default_title: 'Open AgentSync', default_icon: icons }, minimum_chrome_version: '114' },
});

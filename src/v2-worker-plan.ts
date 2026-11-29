import type {Slot,Outcome} from './v2-worker-port';
const slots:readonly Slot[]=['A1','A2','A3','A4','A5'];
type Assignment={
  agentSlot:Slot;status:'ASSIGNED'|'NOT_REQUIRED';role?:string;scope?:string;dependencies?:Slot[];
  allowedFiles?:string[];branch?:string;initializationPrompt?:string;instructionsPrompt?:string;
  workPrompt?:string;acceptanceCriteria?:string[];deliverables?:string[];
};
export type ExecutionPlan={taskId:string;roundId:string;strategy:string;assignments:Assignment[]};
export type PlanContext={taskId:string;roundId:string;baseBranch:string;allowedFiles:string[]};
const assignmentFields=new Set(['agentSlot','status','role','scope','dependencies','allowedFiles','branch',
  'initializationPrompt','instructionsPrompt','workPrompt','acceptanceCriteria','deliverables']);
function record(value:unknown):Record<string,unknown>{
  if(!value||typeof value!=='object'||Array.isArray(value))throw new Error('Expected plan object.');
  return value as Record<string,unknown>;
}
function bounded(value:unknown,max:number):value is string{
  return typeof value==='string'&&!!value.trim()&&value.length<=max;
}
function textList(value:unknown,maxItems:number,maxChars:number):value is string[]{
  return Array.isArray(value)&&value.length<=maxItems&&value.every(x=>bounded(x,maxChars))&&new Set(value).size===value.length;
}
function safePath(value:string):string{
  if(value.length>1000||value.startsWith('/')||value.includes('\\')||/[\x00-\x1f:]/.test(value)||
      value.split('/').some(part=>!part||part==='.'||part==='..')||
      /[?\[\]{}]/.test(value)||value.replace(/\/\*\*$/,'').includes('*'))
    throw new Error('Unrecognized or unsafe repository file scope: '+value);
  return value.replace(/\/\*\*$/,'/');
}
function covers(allowed:string,child:string):boolean{
  return allowed===child||(allowed.endsWith('/')&&child.startsWith(allowed));
}
function overlaps(a:string,b:string):boolean{
  return a===b||covers(a,b)||covers(b,a)||b.startsWith(a+'/')||a.startsWith(b+'/');
}
/**
 * Secondary client-side guard for a server-authorized plan. It cannot approve
 * a plan or create IDs. Unknown glob syntax and absent write scopes fail closed.
 * The server must perform the shared schema and semantic checks first.
 */
export function validateWorkerPlan(raw:string,context:PlanContext):ExecutionPlan{
  if(new TextEncoder().encode(raw).length>300*1024)throw new Error('Plan too large.');
  const p=record(JSON.parse(raw));
  if(Object.keys(p).sort().join(',')!=='assignments,roundId,strategy,taskId'||
    p.taskId!==context.taskId||p.roundId!==context.roundId||!bounded(p.strategy,20000)||
    !Array.isArray(p.assignments)||p.assignments.length!==5)throw new Error('Plan correlation or shape invalid.');
  const seen=new Set<Slot>(),branches=new Set<string>();
  const claimed:string[]=[];
  const allowed=context.allowedFiles.map(safePath);
  const assignments=p.assignments.map((value:unknown):Assignment=>{
    const a=record(value);
    if(Object.keys(a).some(k=>!assignmentFields.has(k))||!slots.includes(a.agentSlot as Slot)||
       seen.has(a.agentSlot as Slot)||!['ASSIGNED','NOT_REQUIRED'].includes(String(a.status)))throw new Error('Invalid or duplicate worker slot.');
    const slot=a.agentSlot as Slot;seen.add(slot);
    if(a.status==='NOT_REQUIRED'){
      if(Object.keys(a).some(k=>k!=='agentSlot'&&k!=='status'))throw new Error('Unused slot cannot carry work or dependencies.');
      return {agentSlot:slot,status:'NOT_REQUIRED'};
    }
    if(!bounded(a.role,200)||!bounded(a.scope,4000)||!bounded(a.workPrompt,20000)||
       !textList(a.acceptanceCriteria,100,4000)||!a.acceptanceCriteria.length||
       !textList(a.deliverables,100,4000)||!a.deliverables.length||
       !textList(a.allowedFiles,500,1000)||!bounded(a.branch,200)||a.branch===context.baseBranch||
       branches.has(a.branch)||!Array.isArray(a.dependencies)||a.dependencies.length>4||
       a.dependencies.some(d=>!slots.includes(d)||d===slot)||new Set(a.dependencies).size!==a.dependencies.length)
      throw new Error('Assigned worker lacks valid scope, branch, dependencies or acceptance evidence.');
    for(const name of ['initializationPrompt','instructionsPrompt'] as const)
      if(a[name]!==undefined&&!bounded(a[name],20000))throw new Error('Invalid '+name);
    const own=a.allowedFiles.map(safePath);
    if(own.some(path=>!allowed.some(root=>covers(root,path))||claimed.some(other=>overlaps(other,path))))
      throw new Error('Unauthorized or conflicting worker file scope.');
    claimed.push(...own);branches.add(a.branch);
    return {...a,agentSlot:slot,status:'ASSIGNED'} as Assignment;
  });
  const bySlot=new Map(assignments.map(a=>[a.agentSlot,a]));
  const visiting=new Set<Slot>(),done=new Set<Slot>();
  function visit(slot:Slot){
    if(visiting.has(slot))throw new Error('Worker dependency cycle.');
    if(done.has(slot))return;
    const a=bySlot.get(slot);
    if(!a||a.status!=='ASSIGNED')throw new Error('Dependency references an unused worker.');
    visiting.add(slot);for(const dep of a.dependencies??[])visit(dep);
    visiting.delete(slot);done.add(slot);
  }
  for(const a of assignments)if(a.status==='ASSIGNED')visit(a.agentSlot);
  return {taskId:context.taskId,roundId:context.roundId,strategy:p.strategy,assignments};
}
/** Only server-accepted results may satisfy a dependency; never use raw worker prose. */
export function readyWorkerSlots(plan:ExecutionPlan,accepted:Partial<Record<Slot,Outcome>>,
  active:ReadonlySet<Slot>,paused:boolean,capacity:number):Slot[]{
  if(paused||!Number.isInteger(capacity)||capacity<1)return [];
  return plan.assignments.filter(a=>a.status==='ASSIGNED'&&!active.has(a.agentSlot)&&
    accepted[a.agentSlot]===undefined&&(a.dependencies??[]).every(dep=>accepted[dep]==='WORK_COMPLETE'))
    .map(a=>a.agentSlot).slice(0,Math.max(0,capacity-active.size));
}
export function roundSlotOutcomes(plan:ExecutionPlan,accepted:Partial<Record<Slot,Outcome>>){
  return plan.assignments.map(a=>({agentSlot:a.agentSlot,outcome:a.status==='NOT_REQUIRED'?'NOT_REQUIRED':accepted[a.agentSlot]}));
}

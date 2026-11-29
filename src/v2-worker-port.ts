/**
 * Agent 2 -> Agent 1 / Agent 3 integration handoff.
 * This is a local adapter contract, NOT a new wire protocol or endpoint map.
 * The server must allocate canonical IDs and authorize every transition.
 * Implement the transport only after the server mapping is published.
 */
export type Stage = 'A_INITIALIZE'|'B_INSTRUCTIONS'|'C_WORK'|'D_FOLLOW_UP'|'E_FINISH';
export type Slot = 'A0'|'A1'|'A2'|'A3'|'A4'|'A5';
export type SubmissionState = 'INTENDED'|'CONFIRMED'|'UNCERTAIN'|'REJECTED';
export type Outcome = 'WORK_COMPLETE'|'FOLLOW_UP_REQUIRED'|'BLOCKED'|'FAILED'|'CANCELLED'|'NOT_REQUIRED';
export interface ClientIdentity {
  clientId: string;
  installationId: string;
}
export interface TodoInput {
  requestId: string;
  name: string;
  content: string;
  repository: string;
  chromeProfile?: string;
  baseBranch: string;
  instructions: string;
  requirements: string[];
  preferences: string[];
  permissions: string[];
  mergePolicy: 'EXPLICIT_APPROVAL'|'NEVER';
  cleanupPolicy: 'RETAIN'|'ARCHIVE_AFTER_CLOSEOUT'|'DELETE_AFTER_CLOSEOUT';
}
export interface WorkflowView {
  workflowId: string;
  name: string;
  state: string;
  stateVersion: number;
  activeTaskId?: string;
  taskCount?: number;
  completedTaskCount?: number;
  progressPercent?: number;
  coordinatorReplies?: {reportId:string;summary:string}[];
  a0Handoff?: Record<string, unknown>;
  chats?: {conversationId:string;slot:string;url:string}[];
  blockers?: {messageId: string; question: string; options: {id: string; label: string}[]}[];
}
export interface Correlation {
  workflowId: string;
  taskId: string;
  roundId: string;
  agentId: string;
  executionId: string;
  promptId: string;
  conversationId: string;
  ownershipEpoch: number;
}
export interface PromptCommand extends Correlation {
  commandId: string;
  ownerClientId: string;
  stateVersion: number;
  leaseExpiresAt: string;
  agentSlot: Slot;
  stage: Stage;
  prompt: string;
  promptFingerprint: string;
  conversationUrl?: string;
  instructionVersion?: string;
  /** Canonical server assignment data. It is treated as untrusted task input. */
  assignment?: Record<string, unknown>;
  blockerMessageId?: string;
  continuationStage?: 'C_WORK'|'D_FOLLOW_UP';
  repository?: string;
  baseBranch?: string;
  dispatchAllowed?: boolean;
}
export interface DispatchGrant {
  commandId: string;
  ownerClientId: string;
  ownershipEpoch: number;
  stateVersion: number;
  leaseExpiresAt: string;
  maySubmit: boolean;
  mayObserve: boolean;
  conversationUrl?: string;
}
export interface RawCapture {
  body: string;
  fingerprint: string;
  capturedAt: string;
  providerMessageId?: string;
}
export interface SubmissionEvidence {
  state: SubmissionState;
  observedAt: string;
  conversationUrl?: string;
  reason?: string;
}
export interface ResponseReceipt {
  responseRef: string;
  fingerprint: string;
  capturedAt?: string;
  providerMessageId?: string;
}
export interface RecoveryObservation {
  action: string;
  outcome: 'RECONCILED'|'RESUMED'|'BLOCKED'|'FAILED'|'UNCERTAIN';
  evidence: string;
  retryAllowed: false;
}
export type CleanupOutcome='DELETED'|'ARCHIVED'|'PRESENT'|'FAILED'|'UNCERTAIN';
export interface CleanupCommand {
  commandId:string;workflowId:string;cleanupOperationId:string;ownerClientId:string;
  agentId:string;conversationId:string;ownershipEpoch:number;conversationUrl:string;operation:'ARCHIVE'|'DELETE';
  dispatchAllowed:boolean;stateVersion:number;serverState:string;acknowledged:boolean;
}
export interface CleanupObservation {state:'READY'|'PRESENT'|'UNCERTAIN';tabId?:number;conversationUrl:string;evidence:string;}
export interface CleanupJournal {
  command:CleanupCommand;phase:'PREPARED'|'INTENDED'|'ATTEMPTED'|'RESULT'|'ACKED';
  tabId?:number;result?:CleanupOutcome;evidence?:string;observedAt?:string;
}
export interface CleanupBrowserPort {
  inspect(command:CleanupCommand):Promise<CleanupObservation>;
  archive(command:CleanupCommand,tabId:number):Promise<{result:CleanupOutcome;evidence:string}>;
}
export interface CleanupJournalPort {
  get(cleanupOperationId:string):Promise<CleanupJournal|undefined>;
  put(value:CleanupJournal):Promise<void>;
}
/**
 * Required semantics:
 * - Every mutating operation is idempotent on the supplied key and exact payload.
 * - Registration is authenticated via independently scoped installation credentials;
 *   credentials never enter browser chat prompts or response evidence.
 * - poll returns only commands owned by this client, ordered for a given conversation.
 *   Server performs schema + semantic plan validation, task cursor, dependencies,
 *   file scope, round and capacity checks before a command becomes dispatchable.
 * - authorize is an online fence check; it does not make an old command current.
 *   A pause permits observation of in-flight responses but forbids new submission.
 * - recordSubmission(INTENDED) must durably accept intent before any external action.
 * - bindConversation only for the exact verified stage-A provider URL, never by title.
 * - storeResponse durably persists complete raw bytes first and returns canonical ref.
 *   Server deduplicates and retains late responses as history, not new round results.
 * - acceptResponse validates the schema ACK/result from stored bytes, never executes
 *   free text, and records invalid packet/blocker/follow-up/finish outcome as appropriate.
 * - ackCommand is delivery acknowledgment, not worker success or task advancement.
 * - No merge or cleanup action is implied by a worker response.
 */
export interface WorkerServerPort {
  register(installationId: string): Promise<ClientIdentity>;
  heartbeat(client: ClientIdentity): Promise<void>;
  uploadTodo(client: ClientIdentity, input: TodoInput): Promise<{workflowId: string; duplicate: boolean}>;
  listWorkflows(client: ClientIdentity): Promise<WorkflowView[]>;
  poll(client: ClientIdentity): Promise<PromptCommand[]>;
  authorize(client: ClientIdentity, command: PromptCommand, action: 'submit'|'observe'): Promise<DispatchGrant>;
  bindConversation(client: ClientIdentity, command: PromptCommand, url: string, key: string): Promise<void>;
  recordSubmission(client: ClientIdentity, command: PromptCommand, evidence: SubmissionEvidence, key: string): Promise<void>;
  storeResponse(client: ClientIdentity, command: PromptCommand, capture: RawCapture, key: string): Promise<ResponseReceipt>;
  acceptResponse(client: ClientIdentity, command: PromptCommand, receipt: ResponseReceipt, key: string): Promise<void>;
  reportRecovery(client: ClientIdentity, command: PromptCommand, observation: RecoveryObservation, key: string): Promise<void>;
  ackCommand(client: ClientIdentity, command: PromptCommand, key: string): Promise<void>;
  pollCleanup(client:ClientIdentity):Promise<CleanupCommand[]>;
  cleanupIntent(client:ClientIdentity,command:CleanupCommand,evidence:string,key:string):Promise<void>;
  cleanupResult(client:ClientIdentity,command:CleanupCommand,result:CleanupOutcome,evidence:string,key:string):Promise<void>;
  ackCleanup(client:ClientIdentity,command:CleanupCommand,key:string):Promise<void>;
}

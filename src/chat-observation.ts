// Wire contract: schemas/chat-observation.schema.json. Unknown is never a negative detection.
export type CommonChatObservation = {
  chat:'NEW'|'UNKNOWN'; activity:'IDLE'|'WORKING'|'UNKNOWN';
  prompt:'READY'|'SUBMITTED'|'UNKNOWN'; composer:'EMPTY'|'NOT_EMPTY'|'UNKNOWN';
  detectors:{voice:boolean|null; arrow:boolean|null; stop:boolean|null};
  lastMessage:string|null; lastResponse:string|null; link:string|null; name:string|null;
  chatType:'CHATGPT_DESKTOP'|'CODEX_DESKTOP'|'CHATGPT_WEB'|'UNKNOWN';
  promptType:'CHAT'|'WORK'|'UNKNOWN'; workspace:'CHATGPT'|'CODEX'|'UNKNOWN';
  controls:{composerVisible:boolean|null;voiceVisible:boolean|null;sendVisible:boolean|null;sendEnabled:boolean|null;
    stopVisible:boolean|null;newChatVisible:boolean|null;chatMenuVisible:boolean|null;attachmentsVisible:boolean|null;
    archiveVisible:boolean|null;deleteVisible:boolean|null;chatModeVisible:boolean|null;workModeVisible:boolean|null;
    effortVisible:boolean|null;copyReplyVisible:boolean|null;searchVisible:boolean|null};
  search:{open:boolean|null;query:string|null;items:string[]};
  diagnostics:{windowDetected:boolean|null;workspaceDetected:boolean|null;composerDetected:boolean|null;
    conversationDetected:boolean|null;lastMessageDetected:boolean|null;lastResponseDetected:boolean|null;searchDetected:boolean|null};
};

export type ChromeSnapshot = {
  pageLoaded:boolean; composerVisible:boolean; composerEmpty:boolean; composerTextTruncated:boolean;
  voiceVisible:boolean; voiceEnabled:boolean; arrowVisible:boolean; arrowEnabled:boolean; stopVisible:boolean; pauseVisible:boolean;
  state:string; latestUserMessage:string; latestUserMessageTruncated:boolean;
  latestReplyText:string; latestReplyTruncated:boolean; conversationUrl:string; hasConversationUrl:boolean; userMessageCount:number;
  composerMode?:'CHAT'|'WORK'|'UNKNOWN'; effort?:'LOW'|'MEDIUM'|'HIGH'|'UNKNOWN';
  search?:{open:boolean|null;query:string|null;items:string[]};
};

export function commonChromeObservation(s:ChromeSnapshot, attemptedPrompt?:string):CommonChatObservation {
  const known=s.pageLoaded && s.composerVisible;
  const stop=known ? s.stopVisible || s.pauseVisible : null;
  const composer=!known||s.composerTextTruncated?'UNKNOWN':s.composerEmpty?'EMPTY':'NOT_EMPTY';
  const submitted=composer==='EMPTY' && !!attemptedPrompt && !s.latestUserMessageTruncated &&
    s.latestUserMessage.replace(/\r\n/g,'\n')===attemptedPrompt.replace(/\r\n/g,'\n');
  const isNew=s.state==='NEW' && !s.hasConversationUrl && s.userMessageCount===0 && !s.latestUserMessage;
  const knownChat=isNew || (s.hasConversationUrl && !!s.conversationUrl && !s.latestUserMessageTruncated && !!s.latestUserMessage);
  const responseKnown=!s.latestReplyTruncated&&!!s.latestReplyText;
  return {
    chat:isNew?'NEW':'UNKNOWN',
    activity:composer==='EMPTY' && stop===true?'WORKING':
      composer==='EMPTY' && stop===false && s.voiceVisible && s.voiceEnabled && knownChat?'IDLE':'UNKNOWN',
    prompt:submitted?'SUBMITTED':composer==='NOT_EMPTY' && s.arrowVisible && s.arrowEnabled?'READY':'UNKNOWN',
    composer,
    detectors:{voice:known?s.voiceVisible:null,arrow:known?s.arrowVisible:null,stop},
    lastMessage:s.latestUserMessageTruncated?null:s.latestUserMessage||null,
    lastResponse:s.latestReplyTruncated?null:s.latestReplyText||null,
    link:s.hasConversationUrl?s.conversationUrl:null,name:null,
    chatType:'CHATGPT_WEB',
    promptType:s.composerMode==='CHAT'||s.composerMode==='WORK'?s.composerMode:'UNKNOWN',
    workspace:'UNKNOWN',
    controls:{composerVisible:known?s.composerVisible:null,voiceVisible:known?s.voiceVisible:null,
      sendVisible:known?s.arrowVisible:null,sendEnabled:known?s.arrowEnabled:null,
      stopVisible:known?(s.stopVisible||s.pauseVisible):null,newChatVisible:null,chatMenuVisible:null,
      attachmentsVisible:null,archiveVisible:null,deleteVisible:null,chatModeVisible:null,workModeVisible:null,
      effortVisible:s.effort!==undefined&&s.effort!=='UNKNOWN',copyReplyVisible:null,
      searchVisible:s.search?.open??null},
    search:{open:s.search?.open??null,query:s.search?.query??null,items:(s.search?.items??[]).slice(0,12)},
    diagnostics:{windowDetected:s.pageLoaded,workspaceDetected:null,composerDetected:known?s.composerVisible:null,
      conversationDetected:s.hasConversationUrl||isNew,lastMessageDetected:!s.latestUserMessageTruncated&&!!s.latestUserMessage,
      lastResponseDetected:responseKnown,searchDetected:s.search?.open??null}
  };
}

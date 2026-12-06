// Wire contract: schemas/chat-observation.schema.json. Unknown is never a negative detection.
export type CommonChatObservation = {
  chat:'NEW'|'UNKNOWN'; activity:'IDLE'|'WORKING'|'UNKNOWN';
  prompt:'READY'|'SUBMITTED'|'UNKNOWN'; composer:'EMPTY'|'NOT_EMPTY'|'UNKNOWN';
  detectors:{voice:boolean|null; arrow:boolean|null; stop:boolean|null};
  lastMessage:string|null; lastResponse:string|null; link:string|null; name:string|null;
};

export type ChromeSnapshot = {
  pageLoaded:boolean; composerVisible:boolean; composerEmpty:boolean; composerTextTruncated:boolean;
  voiceVisible:boolean; voiceEnabled:boolean; arrowVisible:boolean; arrowEnabled:boolean; stopVisible:boolean; pauseVisible:boolean;
  state:string; latestUserMessage:string; latestUserMessageTruncated:boolean;
  latestReplyText:string; latestReplyTruncated:boolean; conversationUrl:string; hasConversationUrl:boolean; userMessageCount:number;
};

export function commonChromeObservation(s:ChromeSnapshot, attemptedPrompt?:string):CommonChatObservation {
  const known=s.pageLoaded && s.composerVisible;
  const stop=known ? s.stopVisible || s.pauseVisible : null;
  const composer=!known||s.composerTextTruncated?'UNKNOWN':s.composerEmpty?'EMPTY':'NOT_EMPTY';
  const submitted=composer==='EMPTY' && !!attemptedPrompt && !s.latestUserMessageTruncated &&
    s.latestUserMessage.replace(/\r\n/g,'\n')===attemptedPrompt.replace(/\r\n/g,'\n');
  const isNew=s.state==='NEW' && !s.hasConversationUrl && s.userMessageCount===0 && !s.latestUserMessage;
  const knownChat=isNew || (s.hasConversationUrl && !!s.conversationUrl && !s.latestUserMessageTruncated && !!s.latestUserMessage);
  return {
    chat:isNew?'NEW':'UNKNOWN',
    activity:composer==='EMPTY' && stop===true?'WORKING':
      composer==='EMPTY' && stop===false && s.voiceVisible && s.voiceEnabled && knownChat?'IDLE':'UNKNOWN',
    prompt:submitted?'SUBMITTED':composer==='NOT_EMPTY' && s.arrowVisible && s.arrowEnabled?'READY':'UNKNOWN',
    composer,
    detectors:{voice:known?s.voiceVisible:null,arrow:known?s.arrowVisible:null,stop},
    lastMessage:s.latestUserMessageTruncated?null:s.latestUserMessage||null,
    lastResponse:s.latestReplyTruncated?null:s.latestReplyText||null,
    link:s.hasConversationUrl?s.conversationUrl:null,name:null
  };
}

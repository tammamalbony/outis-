// Wire contract: schemas/chat-observation.schema.json. Unknown is never a negative detection.
export type CommonChatObservation = {
  chat:'NEW'|'UNKNOWN'; activity:'IDLE'|'WORKING'|'UNKNOWN';
  prompt:'READY'|'SUBMITTED'|'UNKNOWN'; composer:'EMPTY'|'NOT_EMPTY'|'UNKNOWN';
  detectors:{voice:boolean|null; arrow:boolean|null; stop:boolean|null};
  lastMessage:string|null; lastResponse:string|null; link:string|null; name:string|null;
};

export type ChromeSnapshot = {
  pageLoaded:boolean; composerVisible:boolean; composerEmpty:boolean; composerTextTruncated:boolean;
  voiceVisible:boolean; arrowVisible:boolean; stopVisible:boolean; pauseVisible:boolean;
  state:string; latestUserMessage:string; latestUserMessageTruncated:boolean;
  latestReplyText:string; latestReplyTruncated:boolean; conversationUrl:string; hasConversationUrl:boolean;
};

export function commonChromeObservation(s:ChromeSnapshot):CommonChatObservation {
  const known=s.pageLoaded && s.composerVisible;
  const stop=known ? s.stopVisible || s.pauseVisible : null;
  return {
    chat:s.state==='NEW'?'NEW':'UNKNOWN',
    activity:stop===true?'WORKING':known && s.state==='IDLE'?'IDLE':'UNKNOWN',
    prompt:s.state==='PROMPT_READY'?'READY':s.state==='SUBMITTED'?'SUBMITTED':'UNKNOWN',
    composer:!known||s.composerTextTruncated?'UNKNOWN':s.composerEmpty?'EMPTY':'NOT_EMPTY',
    detectors:{voice:known?s.voiceVisible:null,arrow:known?s.arrowVisible:null,stop},
    lastMessage:s.latestUserMessageTruncated?null:s.latestUserMessage||null,
    lastResponse:s.latestReplyTruncated?null:s.latestReplyText||null,
    link:s.hasConversationUrl?s.conversationUrl:null,name:null
  };
}

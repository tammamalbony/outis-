import test from 'node:test';
import assert from 'node:assert/strict';
import {commonChromeObservation} from '../src/chat-observation.ts';

const base={pageLoaded:true,composerVisible:true,composerEmpty:true,composerTextTruncated:false,
  voiceVisible:true,voiceEnabled:true,arrowVisible:false,arrowEnabled:false,stopVisible:false,pauseVisible:false,state:'IDLE',
  latestUserMessage:'hello',latestUserMessageTruncated:false,latestReplyText:'ready',latestReplyTruncated:false,
  conversationUrl:'https://chatgpt.com/c/123',hasConversationUrl:true,userMessageCount:1};
test('maps independently observed chat, composer, controls and turns',()=>{
  const o=commonChromeObservation(base);
  assert.equal(o.activity,'IDLE'); assert.equal(o.composer,'EMPTY');
  assert.deepEqual(o.detectors,{voice:true,arrow:false,stop:false});
  assert.equal(o.lastMessage,'hello'); assert.equal(o.lastResponse,'ready');
  assert.equal(o.link,base.conversationUrl);
});
test('does not interpret missing evidence or truncated content as idle or complete',()=>{
  const o=commonChromeObservation({...base,pageLoaded:false,latestUserMessageTruncated:true,latestReplyTruncated:true});
  assert.equal(o.activity,'UNKNOWN'); assert.equal(o.composer,'UNKNOWN');
  assert.deepEqual(o.detectors,{voice:null,arrow:null,stop:null});
  assert.equal(o.lastMessage,null); assert.equal(o.lastResponse,null);
});
test('a draft can be ready while activity remains unknown',()=>{
  const o=commonChromeObservation({...base,pauseVisible:true,composerEmpty:false,arrowVisible:true,arrowEnabled:true,state:'PROMPT_READY'});
  assert.equal(o.activity,'UNKNOWN'); assert.equal(o.prompt,'READY'); assert.equal(o.composer,'NOT_EMPTY');
});
test('only an empty composer with stop is working and idle needs an enabled voice',()=>{
  assert.equal(commonChromeObservation({...base,stopVisible:true}).activity,'WORKING');
  assert.equal(commonChromeObservation({...base,voiceEnabled:false}).activity,'UNKNOWN');
  assert.equal(commonChromeObservation({...base,composerEmpty:false,arrowVisible:true,arrowEnabled:false}).prompt,'UNKNOWN');
});
test('submission requires the exact attempted prompt and an empty composer',()=>{
  assert.equal(commonChromeObservation(base,'hello').prompt,'SUBMITTED');
  assert.equal(commonChromeObservation(base,'different').prompt,'UNKNOWN');
  assert.equal(commonChromeObservation({...base,latestUserMessageTruncated:true},'hello').prompt,'UNKNOWN');
  assert.equal(commonChromeObservation({...base,composerEmpty:false},'hello').prompt,'UNKNOWN');
});
test('idle existing chat requires its link and last submitted message',()=>{
  assert.equal(commonChromeObservation({...base,latestUserMessage:''}).activity,'UNKNOWN');
  assert.equal(commonChromeObservation({...base,hasConversationUrl:false}).activity,'UNKNOWN');
  const fresh=commonChromeObservation({...base,state:'NEW',hasConversationUrl:false,conversationUrl:'',userMessageCount:0,latestUserMessage:''});
  assert.equal(fresh.chat,'NEW'); assert.equal(fresh.activity,'IDLE');
});

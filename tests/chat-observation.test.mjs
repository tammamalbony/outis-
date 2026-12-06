import test from 'node:test';
import assert from 'node:assert/strict';
import {commonChromeObservation} from '../src/chat-observation.ts';

const base={pageLoaded:true,composerVisible:true,composerEmpty:true,composerTextTruncated:false,
  voiceVisible:true,arrowVisible:false,stopVisible:false,pauseVisible:false,state:'IDLE',
  latestUserMessage:'hello',latestUserMessageTruncated:false,latestReplyText:'ready',latestReplyTruncated:false,
  conversationUrl:'https://chatgpt.com/c/123',hasConversationUrl:true};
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
test('stop or pause means working even when a draft is ready',()=>{
  const o=commonChromeObservation({...base,pauseVisible:true,composerEmpty:false,arrowVisible:true,state:'PROMPT_READY'});
  assert.equal(o.activity,'WORKING'); assert.equal(o.prompt,'READY'); assert.equal(o.composer,'NOT_EMPTY');
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {promptContentForRecord,requireMatchingPrompt} from '../src/v2-prompt-recovery.ts';

const hash=async text=>createHash('sha256').update(text).digest('hex');

test('a saved request survives a changed server prompt and must match its recorded fingerprint',async()=>{
  const old='Original prompt with café';
  const restored=promptContentForRecord('Updated prompt',{body:{content:old}});
  assert.equal(restored,old);
  await requireMatchingPrompt(restored,await hash(old),hash);
  await assert.rejects(requireMatchingPrompt(restored,await hash('other'),hash),/Reconcile/);
  assert.throws(()=>promptContentForRecord('Updated prompt',{body:{content:''}}),/Reconcile/);
  assert.equal(promptContentForRecord('New prompt'),'New prompt');
});

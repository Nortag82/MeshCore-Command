import test from 'node:test';
import assert from 'node:assert/strict';
import {detectorWriteFrame,parseDetectorStatus} from './detector-settings.js';

test('detector options encode the complete recipient and direct routing flag', () => {
  const key = 'aa'.repeat(32);
  for (const flags of [1,2,3,5,6,7]) {
    const command = detectorWriteFrame({flags,interval:600,recipient:key});
    assert.deepEqual([...command.slice(0,4)],[0x70,flags,88,2]);
    assert.deepEqual([...command.slice(4)],Array(32).fill(170));
  }
  assert.throws(()=>detectorWriteFrame({flags:1,interval:60,recipient:'aabb'}),/recipient/);
  assert.throws(()=>detectorWriteFrame({flags:1,interval:29,recipient:key}),/interval/);
  assert.deepEqual([...detectorWriteFrame({flags:0,interval:30,recipient:''}).slice(4)],Array(32).fill(0));
});

test('detector status reports the hardware input, clock and bench counters', () => {
  const response = new Uint8Array(46);
  response.set([0x70,5,60,0]);
  response.fill(0xbb,4,36);
  response.set([4,1,0x05,0x01,0,0,2,0,0,0],36);
  assert.deepEqual(parseDetectorStatus(response),{
    flags:5,interval:60,recipient:'bb'.repeat(32),pin:4,clock:true,observed:261,sent:2
  });
  assert.throws(()=>parseDetectorStatus(response.slice(0,45)),/unexpected/);
});

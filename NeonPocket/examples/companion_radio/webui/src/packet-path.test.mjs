import test from 'node:test';
import assert from 'node:assert/strict';
import {createCipheriv, createHash, createHmac} from 'node:crypto';
import {createChannelPathCapture, describeRepeaterHop, parseObservedPacket, storedChannelPath} from './packet-path.js';

const secret = Uint8Array.from({length: 16}, (_, index) => index + 1);
const message = {senderTimestamp: 1_700_000_000, text: 'M7ABC: Hello from the channel', pathLen: 0x42, snr: 7.25};

// Independent Node crypto implementation of the standard MeshCore wire format.
function packet(hops = [0x12, 0x34, 0xab, 0xcd], {route = 1, text = message.text, snr = message.snr, key = secret} = {}) {
  const bytes = Buffer.from(text, 'utf8');
  const plain = Buffer.alloc(Math.ceil((5 + bytes.length) / 16) * 16);
  plain.writeUInt32LE(message.senderTimestamp);
  bytes.copy(plain, 5);
  const cipher = createCipheriv('aes-128-ecb', key, null).setAutoPadding(false);
  const ciphertext = Buffer.concat([cipher.update(plain), cipher.final()]);
  const macKey = Buffer.alloc(32);
  macKey.set(key);
  const mac = createHmac('sha256', macKey).update(ciphertext).digest();
  const channel = createHash('sha256').update(key).digest()[0];
  const transport = route === 0 ? [1, 2, 3, 4] : [];
  return {lastSnr: snr, raw: Uint8Array.from([0x14 | route, ...transport, message.pathLen, ...hops, channel, ...mac.subarray(0, 2), ...ciphertext])};
}

test('captures the queued scoped flood packet and keeps two-byte repeater IDs in order', async () => {
  const capture = createChannelPathCapture();
  const sample = packet(undefined, {route: 0, text: 'M7ABC: Grüße from 40m'});
  capture.receive(sample);
  assert.equal(await capture.match(message, secret), undefined);
  capture.messageWaiting();
  const received = {...message, text: 'M7ABC: Grüße from 40m'};
  assert.deepEqual(await capture.match(received, secret), ['1234','abcd']);
  assert.deepEqual(storedChannelPath(['1234','abcd'], received.pathLen), ['1234','abcd']);
  assert.equal(storedChannelPath(['1234','bad'], received.pathLen), undefined);
  assert.equal(storedChannelPath(['1234'], received.pathLen), undefined);
  assert.equal(parseObservedPacket(sample.raw.slice(0, 9)), null);
});

test('rejects unrelated, stale, tampered and ambiguous copies', async () => {
  let time = 0;
  const capture = createChannelPathCapture(() => time);
  const record = sample => { capture.receive(sample); capture.messageWaiting(); };
  record(packet(undefined, {snr: 5}));
  record(packet(undefined, {text: 'M7ABC: A different message'}));
  record(packet(undefined, {key: new Uint8Array(16).fill(9)}));
  record(packet(undefined, {route: 2}));
  const tampered = packet();
  tampered.raw[7] ^= 0xff;
  record(tampered);
  assert.equal(await capture.match(message, secret), undefined);
  record(packet());
  assert.deepEqual(await capture.match(message, secret), ['1234','abcd']);
  assert.equal(await capture.match({...message,senderTimestamp: message.senderTimestamp + 1}, secret), undefined);
  record(packet([0x12, 0x34, 0xee, 0xff]));
  assert.equal(await capture.match(message, secret), undefined);
  time += 120_001;
  assert.equal(await capture.match(message, secret), undefined);
  record(packet());
  capture.clear();
  assert.equal(await capture.match(message, secret), undefined);
});

test('short IDs resolve only to unambiguous saved repeaters', () => {
  const repeater = {type: 2, publicKey: Uint8Array.of(0x12, 0x34, 0x56), advName: 'Hill'};
  const other = {type: 1, publicKey: Uint8Array.of(0x12, 0xab, 0xcd), advName: 'Station'};
  assert.equal(describeRepeaterHop('1234', [repeater, other]), 'Hill');
  assert.equal(describeRepeaterHop('12', [repeater, other]), 'Ambiguous ID');
  assert.equal(describeRepeaterHop('12ab', [repeater, other]), 'Unknown repeater');
  assert.equal(describeRepeaterHop('ffff', [repeater, other]), 'Unknown repeater');
});

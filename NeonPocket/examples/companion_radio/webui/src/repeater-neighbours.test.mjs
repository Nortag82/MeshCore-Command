import test from 'node:test';
import assert from 'node:assert/strict';
import { EventEmitter } from 'node:events';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';
import { NEIGHBOUR_FRESH_MS, recentNeighbours, requestNeighbourPage } from './repeater-neighbours.js';

const constants = { BinaryRequestTypes: { GetNeighbours: 6 },
  ResponseCodes: { Sent: 'sent', Err: 'err' }, PushCodes: { BinaryResponse: 'reply' } };
const key = new Uint8Array(32);

test('hides expired neighbours and filters discovery to entries heard since it began', () => {
  const now = 2_000_000;
  const duringScan = {heardAt: now - 50_000};
  const beforeScan = {heardAt: now - 61_000};
  const expired = {heardAt: now - NEIGHBOUR_FRESH_MS};
  const entries = [beforeScan, {heardAt: now + 1}, expired, duringScan, {}];
  assert.deepEqual(recentNeighbours(entries, now), [duringScan, beforeScan]);
  assert.deepEqual(recentNeighbours(entries, now, now - 60_000), [duringScan]);
  assert.deepEqual(recentNeighbours([duringScan, beforeScan], duringScan.heardAt + NEIGHBOUR_FRESH_MS), []);
});

test('ignores other tags until the selected repeater neighbour page arrives', async () => {
  const radio = new EventEmitter();
  radio.sendCommandSendBinaryReq = async (publicKey, request) => {
    assert.equal(publicKey, key);
    assert.deepEqual([...request.slice(0, 7)], [6, 0, 10, 14, 0, 0, 8]);
    radio.emit('sent', { expectedAckCrc: 8, estTimeout: 5000 });
    radio.emit('reply', { tag: 7, responseData: new Uint8Array(0) });
    const bytes = new Uint8Array(17);
    const view = new DataView(bytes.buffer);
    view.setUint16(0, 20, true);
    view.setUint16(2, 1, true);
    bytes.fill(2, 4, 12);
    view.setUint32(12, 400, true);
    view.setInt8(16, -60);
    radio.emit('reply', { tag: 8, responseData: bytes });
  };
  const page = await requestNeighbourPage(radio, key, constants, 14);
  assert.deepEqual(page, { totalNeighboursCount: 20, neighbours: [
    { publicKeyPrefix: new Uint8Array(8).fill(2), heardSecondsAgo: 400, snr: -15 }
  ] });
  assert.equal(radio.eventNames().length, 0);
});

test('distinguishes an empty table, an invalid page, and a timeout', async () => {
  const radio = new EventEmitter();
  radio.sendCommandSendBinaryReq = async () => {
    radio.emit('sent', { expectedAckCrc: 0, estTimeout: 0 });
    radio.emit('reply', { tag: 0, responseData: new Uint8Array(4) });
  };
  assert.deepEqual(await requestNeighbourPage(radio, key, constants, 0), { totalNeighboursCount: 0, neighbours: [] });
  radio.sendCommandSendBinaryReq = async () => {
    radio.emit('sent', { expectedAckCrc: 0, estTimeout: 0 });
    radio.emit('reply', { tag: 0, responseData: Uint8Array.of(1, 0, 1, 0) });
  };
  await assert.rejects(requestNeighbourPage(radio, key, constants, 0), /invalid neighbour page/);
  radio.sendCommandSendBinaryReq = async () => {};
  await assert.rejects(requestNeighbourPage(radio, key, constants, 0, 10, { acknowledgeMs: 10 }), /did not acknowledge/);
  radio.sendCommandSendBinaryReq = async () => { radio.emit('sent', { expectedAckCrc: 0, estTimeout: 0 }); };
  await assert.rejects(requestNeighbourPage(radio, key, constants, 0, 10, { extraMs: 10 }), /did not return a neighbour list/);
  assert.equal(radio.eventNames().length, 0);
});

test('refresh signs in with a saved password before requesting pages', async () => {
  const source = readFileSync(new URL('./repeaters.js', import.meta.url), 'utf8');
  const start = source.indexOf(' let refreshingNeighbours =');
  const end = source.indexOf(" $('repeat-neighbours').onclick", start);
  assert.ok(start >= 0 && end > start);
  const contact = { publicKey: key }, calls = [];
  const status = {}, mapStatus = {}, list = {replaceChildren() {}}, button = {}, password = { value: '' };
  const radio = { async login(publicKey, password) {
    assert.equal(publicKey, key);
    assert.equal(password, 'saved test password');
    calls.push('login');
  } };
  const context = vm.createContext({
    $: id => ({ 'neighbour-refresh-status': status, 'repeat-neighbours': button, 'repeat-password': password,
      'neighbour-map-status': mapStatus, 'neighbour-list': list })[id],
    clearTimeout, neighbourLayer: null, Date: {now: () => 200_000},
    state: { connected: true }, picked: () => contact, requireRepeater: () => contact,
    getConnection: () => radio, exclusive: action => action(), hex: () => 'key',
    credential: async () => ({ password: 'saved test password' }),
    loggedKey: '', loggedConnection: null, Constants: constants, logger() {},
    requestNeighbourPage: async (connection, publicKey, constants, offset) => {
      assert.equal(connection, radio);
      assert.equal(publicKey, key);
      calls.push(offset);
      return { totalNeighboursCount: 2, neighbours: [{snr: -7, heardSecondsAgo: 30}] };
    },
    drawNeighbours: (peer, {entries, total, discoveryStartedAt}) => {
      assert.equal(peer, contact);
      assert.equal(entries.length, 2);
      assert.equal(total, 2);
      assert.equal(entries[0].heardAt, 170_000);
      assert.equal(discoveryStartedAt, 0);
    },
  });
  vm.runInContext(source.slice(start, end), context);
  assert.equal(await context.refreshNeighbours(), 2);
  assert.deepEqual(calls, ['login', 0, 1]);
  assert.match(status.textContent, /Received 2 of 2/);
  assert.equal(button.disabled, false);
});

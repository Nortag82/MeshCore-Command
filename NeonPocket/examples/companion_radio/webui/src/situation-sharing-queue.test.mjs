import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import vm from 'node:vm';

const source = readFileSync(new URL('./situation-map.js', import.meta.url), 'utf8');
function section(start, end) {
  const from = source.indexOf(start), to = source.indexOf(end, from);
  assert.ok(from >= 0 && to > from);
  return source.slice(from, to);
}

function harness({paused = false, type = 'marker'} = {}) {
  const ownerKey = 'a'.repeat(64);
  const peer = 'b'.repeat(64);
  const other = 'c'.repeat(64);
  const entry = {type, peer, id: '0123456789ab', revision: 1, next: 0};
  const remaining = {...entry, peer: other};
  let queue = [entry, remaining], saved, accept = true, storageFails = false, sendStarted, handedOff;
  const sends = [];
  const object = {owner: ownerKey, ...entry, deleted: true, name: 'test'};
  const elements = new Map();
  const element = () => ({
    textContent: '', disabled: false, children: [],
    get firstChild() { return this.children[0]; },
    setAttribute() {},
    append(...children) { this.children.push(...children); },
    replaceChildren(...children) { this.children = children; }
  });
  const $ = id => {
    if (!elements.has(id)) elements.set(id, element());
    return elements.get(id);
  };
  const sendReady = new Promise(resolve => { sendStarted = resolve; });
  const sendHandedOff = new Promise(resolve => { handedOff = resolve; });
  const context = vm.createContext({
    $, document: {createElement: element}, confirm: () => accept, Date, setTimeout, clearTimeout,
    node: ownerKey, owner: () => ownerKey, keyOk: () => true, load() {}, map: null,
    state: {connected: true, contacts: []}, hex: value => value,
    queue, queuePaused: paused, queueRenderSignature: '', activeQueueEntry: null, activeWait: null,
    areas: type === 'area' ? [object] : [], items: type === 'marker' ? [object] : [],
    busy: false, batchCancel: false, persist() {}, persistAreas() {}, areaStatus() {},
    encodeSituation: () => 'marker', encodeAreaPackets: () => ['part 1', 'part 2'],
    localStorage: {setItem(key, value) {
      assert.equal(key, 'meshcore-situation-queue-v1:' + ownerKey);
      if (storageFails) throw Error('full');
      saved = JSON.parse(value);
    }},
    secureComs: {
      verifiedContacts: () => [{publicKey: peer}, {publicKey: other}],
      async sendObject(target, payload, delivery, canSend) {
        await new Promise(resolve => sendStarted(resolve));
        if (!canSend()) throw Error('cancelled before radio send');
        sends.push({target, payload});
        handedOff();
      }
    }
  });
  vm.runInContext(section('function waitForAck(', 'function enqueueDeliveries(') +
    section('function removeQueueEntry(', 'function kickQueue('), context);
  const log = $('situation-bulk-log');
  const removeButton = () => log.children[0].children[1];
  return {
    context, entry, remaining, object, sendReady, sendHandedOff, sends, $, removeButton,
    setAccept: value => { accept = value; },
    failStorage: () => { storageFails = true; },
    get saved() { return saved; }
  };
}

test('a queue row removes only that recipient, after confirmation, while paused', () => {
  const h = harness({paused: true});
  h.context.renderQueue();
  const button = h.removeButton();
  assert.equal(button.textContent, 'Remove from queue');
  h.context.renderQueue();
  assert.equal(h.removeButton(), button, 'polling keeps the existing button');
  h.setAccept(false);
  button.onclick();
  assert.equal(h.context.queue.length, 2);
  h.setAccept(true);
  button.onclick();
  assert.deepEqual(h.saved, {paused: true, entries: [h.remaining]});
  assert.equal(h.object.deleted, true);
  assert.match(h.$('situation-queue-feedback').textContent, /removed/i);
});

test('a failed save leaves the delivery queued', () => {
  const h = harness();
  h.context.renderQueue();
  h.failStorage();
  h.removeButton().onclick();
  assert.equal(h.context.queue[0], h.entry);
  assert.match(h.$('situation-queue-feedback').textContent, /still queued/i);
});

for (const type of ['marker', 'area']) {
  test('removing an active ' + type + ' prevents radio handoff and retry', async () => {
    const h = harness({type});
    const pumping = h.context.pumpQueue();
    const unblock = await h.sendReady;
    h.removeButton().onclick();
    unblock();
    await pumping;
    assert.deepEqual(h.sends, []);
    assert.deepEqual(h.saved, {paused: false, entries: [h.remaining]});
    assert.equal(h.context.queue.length, 1);
    assert.equal(h.context.activeQueueEntry, null);
  });
}


test('removal stops the remaining area fragments after a packet is handed off', async () => {
  const h = harness({type: 'area'});
  const pumping = h.context.pumpQueue();
  const unblock = await h.sendReady;
  unblock();
  await h.sendHandedOff;
  h.removeButton().onclick();
  await pumping;
  assert.equal(h.sends.length, 1);
  assert.deepEqual(h.saved, {paused: false, entries: [h.remaining]});
});

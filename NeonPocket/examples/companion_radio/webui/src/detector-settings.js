import {rawRadioCommand} from './radio-backup.js';

const command = 0x70;
const hex = bytes => Array.from(bytes,value=>value.toString(16).padStart(2,'0')).join('');

export function parseDetectorStatus(bytes) {
  if (bytes.length !== 46 || bytes[0] !== command) throw Error('The detector returned an unexpected reply.');
  const data = new DataView(bytes.buffer,bytes.byteOffset,bytes.byteLength);
  return {flags:bytes[1],interval:data.getUint16(2,true),recipient:hex(bytes.slice(4,36)),pin:bytes[36],
    clock:bytes[37] === 1,observed:data.getUint32(38,true),sent:data.getUint32(42,true)};
}

export function detectorWriteFrame({flags,interval,recipient}) {
  if (!Number.isInteger(flags) || flags < 0 || flags > 7 || !Number.isInteger(interval) || interval < 30 || interval > 3600)
    throw Error('Enter an alert interval from 30 to 3,600 seconds.');
  if ((flags & 3) && !/^[0-9a-f]{64}$/.test(recipient)) throw Error('Choose a recipient from the radio’s contacts.');
  const frame = new Uint8Array(36);
  frame[0] = command;
  frame[1] = flags;
  new DataView(frame.buffer).setUint16(2,interval,true);
  if (recipient) frame.set(recipient.match(/../g).map(byte=>parseInt(byte,16)),4);
  return frame;
}

export function createDetectorSettings({state,getConnection,exclusive,syncClock}) {
  const $ = id => document.getElementById(id);
  const open = $('detector-settings-open'), dialog = $('detector-settings'), form = $('detector-form');
  const status = $('detector-status'), stats = $('detector-stats'), recipient = $('detector-recipient');
  let radio, owner, busy = false;
  function current() { return state.connected && getConnection() === radio && state.self?.publicKey && hex(state.self.publicKey) === owner; }
  async function exchange(frame) {
    return exclusive(() => {
      if (!current()) throw Error('The selected radio changed.');
      return rawRadioCommand(radio,frame,command,4000);
    });
  }
  function show(settings) {
    recipient.replaceChildren(new Option('Choose a chat contact',''));
    for (const contact of state.contacts) {
      const key = hex(contact.publicKey);
      if (contact.type === 1 && key !== owner) recipient.add(new Option(contact.advName || key.slice(0,12),key));
    }
    recipient.value = settings.recipient;
    $('detector-ble').checked = Boolean(settings.flags & 1);
    $('detector-motion').checked = Boolean(settings.flags & 2);
    $('detector-route').value = settings.flags & 4 ? 'direct' : 'mesh';
    $('detector-interval').value = settings.interval;
    const clock = settings.clock ? 'UTC clock set' : 'Clock unset. Alerts will say Time unavailable.';
    stats.textContent = `PIR input GPIO ${settings.pin} · ${clock} · BLE packets heard ${settings.observed} · Alerts queued ${settings.sent}`;
    form.hidden = false;
  }
  async function action(work) {
    if (busy) return;
    busy = true;
    status.textContent = 'Reading detector…';
    try {
      const settings = parseDetectorStatus(await work());
      if (!current()) throw Error('The selected radio changed.');
      show(settings);
      status.textContent = '';
    } catch (error) {
      status.textContent = error.message === 'Radio rejected the command.'
        ? 'The radio rejected the settings or is running standard firmware. Check the recipient and install the Detector firmware if needed.'
        : error.message;
    } finally { busy = false; }
  }
  open.onclick = () => {
    if (!state.connected || !state.self?.publicKey || busy) return;
    radio = getConnection();
    owner = hex(state.self.publicKey);
    form.hidden = true;
    stats.textContent = '';
    dialog.showModal();
    void action(() => exchange([command]));
  };
  $('detector-close').onclick = () => dialog.close();
  $('detector-refresh').onclick = () => void action(() => exchange([command]));
  $('detector-test-ble').onclick = () => void action(() => exchange([command,255])).then(() => {
    if (current() && !status.textContent) status.textContent = 'Scanning for 15 seconds without sending BLE alerts. Refresh status to read the packet count.';
  });
  $('detector-sync-clock').onclick = () => void action(async () => {
    await exclusive(() => {
      if (!current()) throw Error('The selected radio changed.');
      return syncClock();
    });
    return exchange([command]);
  });
  form.onsubmit = event => {
    event.preventDefault();
    void action(() => {
      const flags = Number($('detector-ble').checked) | (Number($('detector-motion').checked)<<1) |
        ($('detector-route').value === 'direct' ? 4 : 0);
      return exchange(detectorWriteFrame({flags,recipient:recipient.value,interval:$('detector-interval').valueAsNumber}));
    });
  };
  return {update(){open.disabled = !state.connected || !state.self?.publicKey;}};
}

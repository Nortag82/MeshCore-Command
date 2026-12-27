import {contactArguments} from './contact-cleanup.js';
import {rawRadioCommand} from './radio-backup.js';

export function channelMessageParts(message) {
 const body = String(message?.text ?? '');
 if (message?.direction !== 'in' || !String(message.key || '').startsWith('ch:')) return {sender: '', body};
 const match = /^([^\r\n:]{1,80}):\s/.exec(body);
 const sender = match?.[1].trim() || '';
 return {sender, body: sender ? body.slice(match[0].length) : body};
}

export function channelSender(message) {
 return channelMessageParts(message).sender;
}

const encoder = new TextEncoder();

export function parseContactLink(value) {
 const input = String(value ?? '').trim();
 if (input.length > 2048 || !/^meshcore:\/\/contact\/add\?/i.test(input) || /[\x00-\x1f\x7f#]/.test(input))
  throw Error('Paste a MeshCore contact link beginning with meshcore://contact/add.');
 const url = new URL(input);
 const fields = ['name', 'public_key', 'type'];
 if (!fields.every(field => url.searchParams.getAll(field).length === 1))
  throw Error('The link must contain one name, public key and contact type.');
 const name = url.searchParams.get('name');
 const key = url.searchParams.get('public_key');
 const type = url.searchParams.get('type');
 if (!name.trim() || /[\x00-\x1f\x7f-\x9f\u2028\u2029\ufffd]/u.test(name) || encoder.encode(name).length > 31)
  throw Error('The contact name must fit in 31 UTF-8 bytes and contain no control characters.');
 if (!/^[0-9a-f]{64}$/i.test(key) || /^0+$/.test(key))
  throw Error('The contact link must contain a non-zero 32-byte public key.');
 if (!/^[1-4]$/.test(type)) throw Error('The contact type must be Companion, Repeater, Room Server or Sensor.');
 return {name, type: Number(type), publicKey: Uint8Array.from(key.match(/../g), pair => parseInt(pair, 16))};
}

// Legacy MeshCore business cards contain a signed advert packet.
export function parseContactCard(value) {
 if (/^meshcore:\/\/contact\/add\?/i.test(String(value ?? '').trim())) return parseContactLink(value);
 const match = /^meshcore:\/\/([0-9a-f]+)$/i.exec(String(value || '').trim());
 if (!match || match[1].length % 2 || match[1].length > 350) throw Error('Enter a MeshCore contact link, not a channel invite.');
 const card = Uint8Array.from(match[1].match(/../g), pair => parseInt(pair, 16));
 if (card.length < 103 || (card[0] >> 2 & 15) !== 4) throw Error('This is not a complete MeshCore contact advert.');
 const transport = (card[0] & 3) === 0 || (card[0] & 3) === 3 ? 4 : 0;
 const pathOffset = 1 + transport;
 if (pathOffset >= card.length) throw Error('The contact advert is incomplete.');
 const encoded = card[pathOffset], size = (encoded >> 6) + 1, pathBytes = (encoded & 63) * size;
 const payload = pathOffset + 1 + pathBytes;
 if (size > 3 || pathBytes > 64 || payload + 101 > card.length) throw Error('The contact advert has an invalid path or payload.');
 return {card, publicKey: card.slice(payload, payload + 32)};
}

const sameKey = (a,b) => a instanceof Uint8Array && a.length === b.length && a.every((v,i) => v === b[i]);

export async function importContactCard(radio, parsed, {canContinue, newAdvertCode, wait = ms => new Promise(resolve => setTimeout(resolve,ms))}) {
 if (!canContinue()) throw Error('Connect the radio first.');
 if (!parsed.card) {
  const findContact = async () => {
   const contacts = await radio.getContacts();
   if (!canContinue()) throw Error('Radio connection changed. Check Contacts before retrying.');
   return contacts.find(contact => sameKey(contact.publicKey, parsed.publicKey));
  };
  const existing = await findContact();
  if (existing) return existing;
  try {
   await radio.addOrUpdateContact(parsed.publicKey, parsed.type, 0, 255, new Uint8Array(64), parsed.name, 0, 0, 0);
  } catch (error) {
   throw Error(error?.message || 'The radio rejected the contact. Check its available contact capacity.');
  }
  const saved = await findContact();
  if (!saved || saved.type !== parsed.type) throw Error('The radio did not confirm the new contact.');
  return saved;
 }
 let discovered = null;
 const onAdvert = contact => { if (sameKey(contact?.publicKey,parsed.publicKey)) discovered = contact; };
 radio.on(newAdvertCode,onAdvert);
 try {
  const frame = new Uint8Array(parsed.card.length + 1); frame[0] = 18; frame.set(parsed.card,1);
  await rawRadioCommand(radio,frame,0);
  for (let attempt=0; attempt<12; attempt++) {
   if (!canContinue()) throw Error('Radio connection changed; check the contact list before retrying.');
   await wait(500);
   const contacts = await radio.getContacts();
   const found = contacts.find(c => sameKey(c.publicKey,parsed.publicKey));
   if (found) return found;
   if (discovered) {
    const args = contactArguments(discovered); discovered = null;
    if (!canContinue()) throw Error('Radio connection changed; check the contact list before retrying.');
    await radio.addOrUpdateContact(...args);
   }
  }
  throw Error('The radio accepted the contact card but did not confirm the contact. Check the card, contact capacity and radio settings; no contact was removed.');
 } finally { radio.off(newAdvertCode,onAdvert); }
}

// Companion push 0x88 contains an on-air packet, including its packed path.
export function parseObservedPacket(raw) {
  if (!(raw instanceof Uint8Array) || raw.length < 2) return null;
  const header = raw[0], route = header & 3;
  const offset = route === 0 || route === 3 ? 5 : 1;
  if (raw.length <= offset) return null;
  const packedPath = raw[offset], width = (packedPath >> 6) + 1, count = packedPath & 63;
  const payloadOffset = offset + 1 + width * count;
  if (width > 3 || width * count > 64 || payloadOffset >= raw.length) return null;
  const hashes = [];
  for (let index = offset + 1; index < payloadOffset; index += width) {
    hashes.push(raw.slice(index, index + width));
  }
  return {route, flood: route < 2, type: (header >> 2) & 15, packedPath, payloadOffset, hashes};
}

const bytesToHex = bytes => Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');

export function storedChannelPath(value, packedPath) {
  if (!Array.isArray(value) || !Number.isInteger(packedPath) || packedPath < 0 || packedPath > 191) return undefined;
  const width = (packedPath >> 6) + 1, count = packedPath & 63;
  if (value.length !== count || width * count > 64) return undefined;
  return value.every(hash => typeof hash === 'string' && hash.length === width * 2 && /^[0-9a-f]+$/.test(hash))
    ? value : undefined;
}

export function describeRepeaterHop(hash, contacts) {
  const matches = contacts.filter(contact => bytesToHex(contact.publicKey).startsWith(hash));
  if (matches.length > 1) return 'Ambiguous ID';
  if (matches.length === 1 && matches[0].type === 2 && matches[0].advName) return matches[0].advName;
  return 'Unknown repeater';
}

async function channelCiphertext(secret, plain, type) {
  const subtle = crypto.subtle;
  const header = new Uint8Array(32);
  header.set(secret);
  const hash = new Uint8Array(await subtle.digest('SHA-256', secret))[0];
  const [aes, hmac] = await Promise.all([
    subtle.importKey('raw', secret, 'AES-CBC', false, ['encrypt']),
    subtle.importKey('raw', header, {name: 'HMAC', hash: 'SHA-256'}, false, ['sign']),
  ]);
  const encrypted = new Uint8Array(plain.length);
  plain[4] = type;
  for (let offset = 0; offset < plain.length; offset += 16) {
    // MeshCore uses AES-ECB. The first CBC block with a zero IV is the same
    // operation, so keep only that block and discard CBC's extra padding block.
    const block = await subtle.encrypt({name: 'AES-CBC', iv: new Uint8Array(16)}, aes, plain.subarray(offset, offset + 16));
    encrypted.set(new Uint8Array(block, 0, 16), offset);
  }
  const mac = await subtle.sign('HMAC', hmac, encrypted);
  const payload = new Uint8Array(3 + encrypted.length);
  payload[0] = hash;
  payload.set(new Uint8Array(mac, 0, 2), 1);
  payload.set(encrypted, 3);
  return payload;
}

const encoder = new TextEncoder();
const captureLifetime = 120_000;

export function createChannelPathCapture(now = Date.now) {
  let lastPacket, queued = [];
  return {
    receive(sample, packet = parseObservedPacket(sample?.raw)) {
      lastPacket = undefined;
      if (!packet?.flood || packet.type !== 5 || sample.raw[0] >> 6) return;
      const payload = sample.raw.slice(packet.payloadOffset);
      if (payload.length < 19 || (payload.length - 3) % 16 !== 0) return;
      lastPacket = {packet, payload, snr: sample.lastSnr, time: now()};
    },
    messageWaiting() {
      // The radio logs each reception before processing it. A waiting push
      // distinguishes a queued message from a repeat the radio simply overheard.
      if (!lastPacket || now() - lastPacket.time > 2000) return;
      queued.push(lastPacket);
      if (queued.length > 256) queued.shift();
      lastPacket = undefined;
    },
    clear() { queued = []; lastPacket = undefined; },
    async match(message, secret) {
      if (!(secret instanceof Uint8Array) || secret.length !== 16 || !secret.some(Boolean) ||
          !globalThis.crypto?.subtle || !Number.isInteger(message.senderTimestamp) ||
          message.senderTimestamp < 0 || message.senderTimestamp > 0xffffffff) return undefined;
      const text = encoder.encode(message.text);
      const plain = new Uint8Array(Math.ceil((5 + text.length) / 16) * 16);
      const threshold = now() - captureLifetime;
      const candidates = queued.filter(({packet, payload, snr, time}) => time >= threshold &&
        packet.packedPath === message.pathLen && payload.length === plain.length + 3 &&
        (!Number.isFinite(message.snr) || !Number.isFinite(snr) || message.snr === snr));
      if (!candidates.length) return undefined;
      new DataView(plain.buffer).setUint32(0, message.senderTimestamp, true);
      plain.set(text, 5);
      const expected = await channelCiphertext(secret, plain, message.txtType ?? 0);
      let path;
      for (const candidate of candidates) {
        if (!candidate.payload.every((byte, index) => byte === expected[index])) continue;
        const hashes = candidate.packet.hashes.map(bytesToHex);
        if (path && path.some((hash, index) => hash !== hashes[index])) return undefined;
        path = hashes;
      }
      return path;
    },
  };
}

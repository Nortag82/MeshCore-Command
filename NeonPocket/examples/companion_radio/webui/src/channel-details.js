const publicKey = '8b3387e9c5cdea6ac9e5edbaa115cd72';
const encoder = new TextEncoder();

export const channelTypeLabels = {
  public: 'Public channel', hashtag: 'Hashtag channel', private: 'Private channel', channel: 'Channel',
};

export function parseChannelSecret(value) {
  const input = value.trim();
  let bytes;
  if (/^[0-9a-f]{32}$/i.test(input)) {
    bytes = Uint8Array.from(input.match(/../g), value => parseInt(value, 16));
  } else {
    try { bytes = Uint8Array.from(atob(input), char => char.charCodeAt(0)); }
    catch { throw Error('Enter a 16-byte key as 32 hexadecimal characters or base64.'); }
  }
  if (bytes.length !== 16 || bytes.every(byte => byte === 0)) throw Error('Enter a non-zero 16-byte channel key.');
  return bytes;
}

export function publicChannelSecret() {
  return parseChannelSecret(publicKey);
}

export async function hashtagChannelSecret(name) {
  return new Uint8Array((await crypto.subtle.digest('SHA-256', encoder.encode(name))).slice(0, 16));
}

export async function describeChannel(channel) {
  const { name, secret } = channel;
  if (!secret || secret.length !== 16 || !secret.some(byte => byte !== 0)) return { ...channel, type: 'channel' };
  const matches = expected => secret.every((byte, index) => byte === expected[index]);
  if (matches(publicChannelSecret())) return { ...channel, type: 'public' };
  if (name.startsWith('#')) {
    if (!crypto.subtle) return { ...channel, type: 'channel' };
    if (matches(await hashtagChannelSecret(name))) return { ...channel, type: 'hashtag' };
  }
  return { ...channel, type: 'private' };
}

function validateName(name) {
  if (!name || name !== name.trim() || encoder.encode(name).length > 31 || /[\x00-\x1f\x7f]/.test(name))
    throw Error('Channel name must be 1–31 UTF-8 bytes with no control characters or surrounding spaces.');
}

export function parseChannelInvite(value) {
  let url;
  try { url = new URL(value); }
  catch { throw Error('Paste a valid MeshCore channel invite link.'); }
  if (url.protocol !== 'meshcore:' || url.hostname !== 'channel' || url.pathname !== '/add')
    throw Error('Paste a valid MeshCore channel invite link.');
  const names = url.searchParams.getAll('name'), secrets = url.searchParams.getAll('secret');
  if (names.length !== 1 || secrets.length !== 1) throw Error('The invite must contain one channel name and key.');
  validateName(names[0]);
  return { name: names[0], secret: parseChannelSecret(secrets[0]) };
}

export function channelShareDetails(channel) {
  validateName(channel.name);
  const key = Array.from(channel.secret ?? [], byte => byte.toString(16).padStart(2, '0')).join('');
  parseChannelSecret(key);
  const invite = new URL('meshcore://channel/add');
  invite.searchParams.set('name', channel.name);
  invite.searchParams.set('secret', key);
  return { invite: invite.href, details: `Channel name: ${channel.name}\nShared key (hex): ${key}` };
}

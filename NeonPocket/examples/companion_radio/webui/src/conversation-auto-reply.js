const encoder = new TextEncoder();
const PREFIX = '[Auto]';
const MAX_REPLY_BYTES = 140;
const MAX_SENDER_BYTES = 31;
const MAX_AGE_MS = 120000;
const CONVERSATION_INTERVAL_MS = 60000;
const RADIO_INTERVAL_MS = 10000;
export const DEFAULT_REPLY_TEMPLATE = 'Heard you · {hop_count} · {signal}';

function templateFor(input) {
  if (typeof input.template === 'string') return input.template.trim();
  const fields = Array.isArray(input.fields) ? input.fields : [];
  const parts = [String(input.custom ?? '').trim(), fields.includes('hops') && '{hop_count}',
    fields.includes('signal') && '{signal}'].filter(Boolean);
  return parts.length ? `${PREFIX} ${parts.join(' · ')}` : '';
}

function replySender(name) {
  if (typeof name !== 'string') return 'unknown station';
  const cleaned = name.replace(/[\p{Cc}\u2028\u2029]/gu,' ').trim();
  let result = '', bytes = 0;
  for (const character of cleaned) {
    bytes += encoder.encode(character).length;
    if (bytes > MAX_SENDER_BYTES) break;
    result += character;
  }
  return result.trimEnd() || 'unknown station';
}

export function renderAutoReply(template, {pathLen,snr,senderName}) {
  const count = pathLen & 63, width = (pathLen >> 6) + 1;
  const hopsKnown = Number.isInteger(pathLen) && pathLen >= 0 && pathLen < 192 && count * width <= 64;
  const signalKnown = Number.isFinite(snr) && Math.abs(snr) <= 128;
  const signal = signalKnown ? String(Number(snr.toFixed(1))) : 'unknown';
  const values = {
    hops:hopsKnown ? String(count) : 'unknown',
    snr:signal,
    hop_count:hopsKnown ? `${count} ${count === 1 ? 'hop' : 'hops'}` : 'Hops unavailable',
    signal:signalKnown ? `SNR ${signal} dB` : 'SNR unavailable',
    callsign:replySender(senderName)
  };
  return template.replace(/\{(hops|snr|hop_count|signal|callsign)\}/g, (_, field) => values[field]);
}

export function validateAutoReply(input) {
  const keyword = String(input.keyword ?? '').trim();
  const template = templateFor(input);
  if (keyword.length > 64 || /[\x00-\x1f\x7f]/.test(keyword)) throw Error('Enter a keyword or phrase up to 64 characters.');
  if (/[\x00-\x1f\x7f]/.test(template)) throw Error('Enter the reply on one line.');
  if (encoder.encode(renderAutoReply(template,{senderName:'X'.repeat(MAX_SENDER_BYTES)})).length > MAX_REPLY_BYTES)
    throw Error('Shorten the reply so it fits within 140 UTF-8 bytes, including expanded fields.');
  if (input.enabled && (!keyword || !template)) throw Error('Enter a keyword and the reply you want to send.');
  return {enabled:input.enabled === true,keyword,template};
}

function escapePattern(text) {
  return text.replace(/[.*+?^$\x7b\x7d()|[\]\\]/g,'\\$&');
}

export function automaticReplyText(rule,message,body) {
  if (!rule?.enabled || /^\[auto\](?:\s|$)/i.test(body.trimStart())) return '';
  const boundary = '[^\\p{L}\\p{N}_]';
  const keyword = rule.keyword.split(/\s+/u).map(escapePattern).join('\\s+');
  if (!new RegExp(`(?:^|${boundary})${keyword}(?=$|${boundary})`,'iu').test(body)) return '';
  const text = renderAutoReply(templateFor(rule),message);
  return encoder.encode(text).length <= MAX_REPLY_BYTES ? text : '';
}

export function createAutoReplyRules({storage, getOwner, now = Date.now}) {
  let owner = '', lastReply = -Infinity;
  const recent = new Map();
  const path = owner => `meshcore-conversation-auto-reply-v1:${owner}`;

  function read(owner) {
    if (!owner) return {};
    try {
      const rules = JSON.parse(storage.getItem(path(owner)) || '{}');
      return rules && typeof rules === 'object' && !Array.isArray(rules) ? rules : {};
    } catch { return {}; }
  }

  function get(key) {
    if (!key) return null;
    const saved = read(getOwner())[key];
    if (!saved) return null;
    try { return {...validateAutoReply(saved),since:Number.isFinite(saved.since) ? saved.since : 0}; }
    catch { return null; }
  }

  function save(key,input) {
    const current = getOwner();
    if (!current || !key) throw Error('The conversation is unavailable.');
    const rules = read(current);
    const rule = {...validateAutoReply(input),since:Math.floor(now()/1000)};
    rules[key] = rule;
    storage.setItem(path(current),JSON.stringify(rules));
    return rule;
  }

  function isFresh(message,rule) {
    const age = now() - message.timestamp * 1000;
    return message.direction === 'in' && Number.isFinite(age) && age >= -30000 && age <= MAX_AGE_MS &&
      message.timestamp >= rule.since;
  }

  function match(key,message,body) {
    const current = getOwner();
    if (!current || !key) return null;
    const rule = get(key), time = now();
    if (owner !== current) { owner = current; recent.clear(); lastReply = -Infinity; }
    if (!rule?.enabled || !isFresh(message,rule) || time - lastReply < RADIO_INTERVAL_MS ||
        time - (recent.get(key) ?? -Infinity) < CONVERSATION_INTERVAL_MS) return null;
    const text = automaticReplyText(rule,message,body);
    if (!text) return null;
    for (const [key,at] of recent) if (time - at >= CONVERSATION_INTERVAL_MS) recent.delete(key);
    recent.set(key,time);
    lastReply = time;
    return {text, isCurrent:() => {
      if (getOwner() !== current) return false;
      const latest = get(key);
      return latest?.enabled && latest.since === rule.since && isFresh(message,latest) &&
        JSON.stringify(latest) === JSON.stringify(rule);
    }};
  }

  return {get,save,match};
}

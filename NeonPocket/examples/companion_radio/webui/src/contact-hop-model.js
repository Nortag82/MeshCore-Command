export function advertisedPosition(node) {
  if (!Number.isFinite(node?.advLat) || !Number.isFinite(node?.advLon) || (!node.advLat && !node.advLon)) return null;
  const position = [node.advLat / 1e6, node.advLon / 1e6];
  return Math.abs(position[0]) <= 85.05112878 && Math.abs(position[1]) <= 180 ? position : null;
}

export function hopIndex(contacts, hex) {
  const index = new Map();
  for (const contact of contacts) {
    const key = hex(contact.publicKey);
    if (key.length !== 64) continue;
    for (const length of [2, 4, 6]) {
      const prefix = key.slice(0, length);
      index.set(prefix, index.has(prefix) ? null : contact);
    }
  }
  return index;
}

export function contactHopRoute(contact, index, hex) {
  const length = contact?.outPathLen;
  if (!Number.isInteger(length) || length < -128 || length > 255) return null;
  const packed = length & 255, count = packed & 63, width = (packed >> 6) + 1;
  if (width > 3 || count * width > 64 ||
      (count && (!contact.outPath?.slice || contact.outPath.length < count * width))) return null;
  const prefixes = Array.from({length:count}, (_, hop) => hex(contact.outPath.slice(hop * width,(hop + 1) * width)));
  return resolveHopRoute(prefixes,index);
}

export function resolveHopRoute(prefixes,index) {
  return prefixes.map(prefix => {
    const match = index.get(prefix);
    if (match?.type === 2) return {prefix, repeater:match};
    return {prefix, repeater:null, issue:match === null ? 'ambiguous ID' : 'unknown repeater'};
  });
}

export function heardChannelRoutes(messages,index,readSender,readPath,channelName) {
  const latest = new Map();
  for (let i = messages.length - 1; i >= 0; i--) {
    const message = messages[i];
    const sender = readSender(message);
    if (!sender) continue;
    const path = readPath(message.repeaterPath,message.pathLen) ?? (message.pathLen === 0 ? [] : null);
    if (!path) continue;
    const channel = message.heardChannel || channelName(message.key);
    const key = JSON.stringify([message.key,channel,sender,path[0] ?? null]);
    if (latest.has(key)) continue;
    latest.set(key,{
      key, contact:{name:sender}, channel,
      reported:null, route:resolveHopRoute([...path].reverse(),index)
    });
  }
  return [...latest.values()];
}

export function groupHopSources(entries,own,getSource) {
  const groups = new Map();
  for (const entry of entries) {
    const anchor = contactHopAnchor(entry.route,own);
    const source = anchor && getSource(anchor,anchor === own);
    if (!source) continue;
    if (!groups.has(source.id)) groups.set(source.id,{anchor,source,entries:[]});
    groups.get(source.id).entries.push(entry);
  }
  return [...groups.values()];
}

// Saved outbound hops are in transmit order. Only the final relay constrains the contact's last leg.
export function contactHopAnchor(route, own) {
  if (!route) return null;
  return route.length ? route.at(-1).repeater : own;
}

export function locatedRouteSegments(positions) {
  return positions.slice(1).flatMap((position, index) =>
    positions[index] && position ? [[positions[index], position]] : []);
}

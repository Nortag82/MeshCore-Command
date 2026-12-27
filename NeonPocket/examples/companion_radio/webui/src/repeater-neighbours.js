const prefixLength = 8;
const entrySize = prefixLength + 5;

export const NEIGHBOUR_FRESH_MS = 15 * 60 * 1000;

export function recentNeighbours(entries, now, discoveryStartedAt = 0) {
  return entries.filter(({heardAt}) => Number.isFinite(heardAt) && heardAt <= now &&
    heardAt >= discoveryStartedAt && now - heardAt < NEIGHBOUR_FRESH_MS)
    .sort((a, b) => b.heardAt - a.heardAt);
}

export function requestNeighbourPage(connection, key, constants, offset, count = 10,
  { acknowledgeMs = 10000, extraMs = 6000, maximumMs = 27000 } = {}) {
  const request = new Uint8Array(11);
  const requestView = new DataView(request.buffer);
  request[0] = constants.BinaryRequestTypes.GetNeighbours;
  request[2] = count;
  requestView.setUint16(3, offset, true);
  request[6] = prefixLength;
  crypto.getRandomValues(request.subarray(7));
  const { Sent, Err } = constants.ResponseCodes;
  const { BinaryResponse } = constants.PushCodes;
  return new Promise((resolve, reject) => {
    const deadline = Date.now() + maximumMs;
    let timer, tag, finished = false;
    function finish(error, value) {
      if (finished) return;
      finished = true;
      clearTimeout(timer);
      connection.off(Sent, onSent);
      connection.off(Err, onError);
      connection.off(BinaryResponse, onReply);
      if (error) reject(error); else resolve(value);
    }
    function onError() { finish(Error('The companion radio rejected the neighbour request.')); }
    function onSent(reply) {
      connection.off(Sent, onSent);
      connection.off(Err, onError);
      if (!Number.isInteger(reply?.expectedAckCrc)) {
        finish(Error('The companion radio returned no request tag.'));
        return;
      }
      tag = reply.expectedAckCrc;
      clearTimeout(timer);
      timer = setTimeout(() => finish(Error('The repeater did not return a neighbour list. Check login, radio path and repeater firmware.')),
        Math.max(0, Math.min(deadline - Date.now(), Math.max(0, Number(reply.estTimeout) || 0) + extraMs)));
    }
    function onReply(reply) {
      if (tag === undefined || reply?.tag !== tag) return;
      try {
        const bytes = reply.responseData;
        if (!(bytes instanceof Uint8Array) || bytes.length < 4) throw Error('The repeater returned an incomplete neighbour list.');
        const data = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
        const totalNeighboursCount = data.getUint16(0, true), resultsCount = data.getUint16(2, true);
        if (resultsCount > count || resultsCount > totalNeighboursCount || bytes.length < 4 + resultsCount * entrySize)
          throw Error('The repeater returned an invalid neighbour page.');
        const neighbours = Array.from({ length: resultsCount }, (_, index) => {
          const start = 4 + index * entrySize;
          return { publicKeyPrefix: bytes.slice(start, start + prefixLength),
            heardSecondsAgo: data.getUint32(start + prefixLength, true),
            snr: data.getInt8(start + prefixLength + 4) / 4 };
        });
        finish(null, { totalNeighboursCount, neighbours });
      } catch (error) { finish(error); }
    }
    connection.on(Sent, onSent);
    connection.on(Err, onError);
    connection.on(BinaryResponse, onReply);
    timer = setTimeout(() => finish(Error('The companion radio did not acknowledge the neighbour request.')),
      Math.min(acknowledgeMs, maximumMs));
    Promise.resolve().then(() => connection.sendCommandSendBinaryReq(key, request)).catch(error =>
      finish(new Error('Could not send the neighbour request.', { cause: error })));
  });
}

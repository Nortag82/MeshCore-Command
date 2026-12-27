import {DAY, HOUR} from './repeater-daylight.js';

const MAX_SNAPSHOTS = 4500;
const METRICS = new Map([[116, 1], [117, 2], [128, 3]]);
const LIMITS = [[0, 1000], [-32.768, 32.767], [0, 65535]];

export function powerHistory(records, now) {
  const unique = new Map();
  for (const record of Array.isArray(records) ? records : []) {
    if (!Array.isArray(record)) continue;
    const [time, ...channels] = record;
    if (!Number.isFinite(time) || time < now - 31 * DAY || time > now) continue;
    const seen = new Map();
    for (const channel of channels) {
      if (!Array.isArray(channel) || channel.length !== 4) continue;
      const [id, ...values] = channel;
      if (!Number.isInteger(id) || id < 1 || id > 255) continue;
      const valid = values.map((value, index) => Number.isFinite(value) &&
        value >= LIMITS[index][0] && value <= LIMITS[index][1] ? value : null);
      if (valid.some(value => value !== null)) seen.set(id, [id, ...valid]);
    }
    unique.set(time, [time, ...seen.values()]);
  }
  return [...unique.values()].sort((a, b) => a[0] - b[0]).slice(-MAX_SNAPSHOTS);
}

export function appendPowerReading(history, decoded, time) {
  const channels = new Map();
  for (const sensor of decoded?.values || []) {
    const index = METRICS.get(sensor.type);
    if (!index || !Number.isFinite(sensor.number)) continue;
    if (!channels.has(sensor.channel)) channels.set(sensor.channel, [sensor.channel, null, null, null]);
    channels.get(sensor.channel)[index] = sensor.number;
  }
  const device = channels.get(1);
  if (!history?.length && channels.size === (device ? 1 : 0) && device?.[2] == null && device?.[3] == null)
    return history ?? [];
  return powerHistory([...(history || []), [time, ...channels.values()]], time);
}

export function powerChannel(records, id, invert = false) {
  if (id == null) return [];
  return records.map(([time, ...channels]) => {
    const [, volts = null, amps = null, watts = null] = channels.find(channel => channel[0] === id) || [];
    const current = amps === null ? null : amps * (invert ? -1000 : 1000);
    // The firmware's standalone power field has 1 W resolution and is unsigned.
    const power = volts !== null && current !== null ? volts * current / 1000 : current < 0 ? null : watts;
    return {time, volts, current, power};
  });
}

function signedAreas(a, b, hours) {
  if (a >= 0 && b >= 0) return [(a + b) * hours / 2, 0];
  if (a <= 0 && b <= 0) return [0, -(a + b) * hours / 2];
  const positive = Math.max(a, b), negative = -Math.min(a, b);
  const split = 2 * (positive + negative);
  return [positive * positive * hours / split, negative * negative * hours / split];
}

export function integratePower(samples, metric, start, end, gapLimit) {
  let coverage = 0, positive = 0, negative = 0;
  for (let index = 1; index < samples.length; index++) {
    const a = samples[index - 1], b = samples[index], duration = b.time - a.time;
    if (!(duration > 0 && duration <= gapLimit) || !Number.isFinite(a[metric]) || !Number.isFinite(b[metric])) continue;
    const left = Math.max(start, a.time), right = Math.min(end, b.time);
    if (right <= left) continue;
    const value = time => a[metric] + (b[metric] - a[metric]) * (time - a.time) / duration;
    const [charge, discharge] = signedAreas(value(left), value(right), (right - left) / HOUR);
    coverage += right - left;
    positive += charge;
    negative += discharge;
  }
  return coverage ? {positive, negative, net:positive - negative, coverage, partial:coverage < end - start} : null;
}

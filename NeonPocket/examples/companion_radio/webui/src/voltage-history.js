const DAY_MS = 24 * 60 * 60 * 1000;
export const WEEK_MS = 7 * DAY_MS;
const BUCKET_MS = 10 * 60 * 1000;

export function voltageRangeStart(range, now = Date.now()) {
  if (range !== 'months') return now - Number(range) * DAY_MS;
  const start = new Date(now), day = start.getDate();
  start.setDate(1);
  start.setMonth(start.getMonth() - 6);
  const lastDay = new Date(start.getFullYear(), start.getMonth() + 1, 0).getDate();
  start.setDate(Math.min(day, lastDay));
  return start.getTime();
}

function archiveBucketSize(age) {
  if (age <= WEEK_MS) return BUCKET_MS;
  return age <= 30 * DAY_MS ? 6 * 60 * 60 * 1000 : DAY_MS;
}

export function pruneVoltageHistory(samples, now = Date.now(), archive = false) {
  const start = archive ? voltageRangeStart('months', now) : now - WEEK_MS;
  const buckets = new Map();
  for (const sample of Array.isArray(samples) ? samples : []) {
    if (!Array.isArray(sample) || sample.length !== 2) continue;
    const [time, voltage] = sample;
    if (!Number.isFinite(time) || !Number.isFinite(voltage) || time < start || time > now || voltage <= 0 || voltage > 1000) continue;
    // Keep established ten-minute detail for the last week and thin older readings to bound storage.
    const size = archive ? archiveBucketSize(now - time) : BUCKET_MS;
    const bucket = `${size}:${Math.floor(time / size)}`, previous = buckets.get(bucket);
    if (!previous || time >= previous[0]) buckets.set(bucket, [time, voltage]);
  }
  return [...buckets.values()].sort((a, b) => a[0] - b[0]);
}

export function deviceVoltage(decoded) {
  const sensor = Array.isArray(decoded?.values) && decoded.values.find(v => v && v.channel === 1 && v.type === 116 && Number.isFinite(v.number));
  return sensor && sensor.number > 0 && sensor.number <= 1000 ? sensor.number : null;
}

export function addVoltageReading(samples, decoded, time = Date.now(), archive = false) {
  const voltage = deviceVoltage(decoded);
  return pruneVoltageHistory(voltage === null ? samples : [...(Array.isArray(samples) ? samples : []), [time, voltage]], time, archive);
}

export function voltageTracePaths(points, gapLimit) {
  const solid = [], gaps = [];
  for (let index = 1; index < points.length; index++) {
    const a = points[index - 1], b = points[index];
    const path = `M${a.x} ${a.y} L${b.x} ${b.y}`;
    (b.time - a.time > gapLimit ? gaps : solid).push(path);
  }
  return {solid: solid.join(' '), gaps: gaps.join(' ')};
}

export function voltageGraphGeometry(samples, now = Date.now(), gapMs = 3600000, start = now - WEEK_MS) {
  const archive = start < now - WEEK_MS;
  const points = pruneVoltageHistory(samples, now, archive).filter(([time]) => time >= start);
  if (!points.length) return {points: [], segments: [], min: null, max: null};
  const values = points.map(p => p[1]), low = Math.min(...values), high = Math.max(...values);
  const padding = Math.max((high - low) * .15, .05);
  const min = Math.max(0, low - padding), max = high + padding;
  const coords = points.map(([time, volts]) => ({time, volts, x: 28 + 264 * (time - start) / (now - start), y: 8 + 60 * (max - volts) / (max - min)}));
  const segments = [];
  for (let i = 1; i < coords.length; i++) {
    const previous = coords[i - 1], point = coords[i];
    const gap = archive ? Math.max(gapMs, archiveBucketSize(now - previous.time) * 2) : gapMs;
    if (point.time - previous.time <= gap) segments.push([previous, point]);
  }
  return {points: coords, segments, min, max};
}

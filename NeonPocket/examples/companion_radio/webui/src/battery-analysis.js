import {DAY, HOUR} from './repeater-daylight.js';

export const MATCH_TOLERANCE = 2 * HOUR;
export const STALE_AFTER = DAY;
export const TREND_THRESHOLD_MV = 20;

export function voltageGapLimit(intervalMinutes) {
  return Math.max(HOUR, (intervalMinutes * 2 + 5) * 60000);
}

export function batteryVoltageWarning(voltage, time, now = Date.now()) {
  if (!Number.isFinite(voltage) || voltage < 2.5 || voltage > 3.5 ||
      !Number.isFinite(time) || time <= 0 || time > now) return null;
  return {critical:voltage <= 3.3, stale:now - time >= STALE_AFTER};
}

function matchingReading(samples, target) {
  let match = null;
  for (const sample of samples) {
    const distance = Math.abs(sample[0] - target);
    if (distance <= MATCH_TOLERANCE && (!match || distance < Math.abs(match[0] - target))) match = sample;
  }
  return match;
}

export function voltageChange(samples, latest, period = DAY) {
  if (!latest) return null;
  const previous = matchingReading(samples, latest[0] - period);
  return previous && {mv:millivolts(latest[1] - previous[1]), elapsed:latest[0] - previous[0], previous};
}

export function voltageSummary(samples, start, now, gapLimit) {
  const latest = samples.at(-1) ?? null;
  const stale = latest !== null && now - latest[0] >= STALE_AFTER;
  const points = samples.filter(([time]) => time >= start && time <= now);
  const gaps = [];
  let previous = start;
  for (const [time] of points) {
    if (time - previous > gapLimit) gaps.push([previous, time]);
    previous = time;
  }
  if (now - previous > gapLimit) gaps.push([previous, now]);
  function change(period) {
    const result = stale ? null : voltageChange(samples, latest, period);
    return result && {mv:result.mv, elapsed:result.elapsed};
  }
  return {latest, stale, points, gaps, day: change(DAY), week: change(7 * DAY)};
}

function median(numbers) {
  if (!numbers.length) return null;
  const sorted = [...numbers].sort((a, b) => a - b);
  const middle = Math.floor(sorted.length / 2);
  return sorted.length % 2 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
}
function millivolts(delta) { return Math.round(delta * 1000); }

export function dailyRecovery(samples, days, now) {
  const measurements = days.map(day => {
    const pre = [], light = [];
    let latest = null;
    for (const sample of samples) {
      const [time, voltage] = sample;
      if (time > now) continue;
      if (time >= day.start && time < day.end && (!latest || time >= latest[0])) latest = sample;
      if (!Number.isFinite(day.rise)) continue;
      if (time >= day.rise - HOUR && time < day.rise) pre.push(voltage);
      if (time >= day.rise && time < day.set) light.push(voltage);
    }
    const change = voltageChange(samples, latest);
    const dayChange = change && {mv:change.mv, current:latest, previous:change.previous};
    return {...day, dayChange, morning: median(pre), morningCount: pre.length,
      peak: light.length ? Math.max(...light) : null, peakCount: light.length};
  });
  return measurements.slice(0, -1).map((day, index) => {
    const next = measurements[index + 1];
    const consecutive = next.date - day.date === DAY;
    const nextMorning = consecutive ? next.morning : null;
    const nextCount = consecutive ? next.morningCount : 0;
    const pending = day.end > now || (consecutive && (next.rise ?? next.end) > now && !nextCount);
    return {...day, nextMorning, nextCount, pending,
      riseMv: day.morning === null || day.peak === null ? null : millivolts(day.peak - day.morning),
      netMv: day.morning === null || nextMorning === null ? null : millivolts(nextMorning - day.morning)};
  });
}

export function morningTrend(rows, currentDate, stale) {
  if (stale) return 'Insufficient data';
  const latest = rows.find(day => day.date === currentDate - DAY);
  if (!latest || latest.morningCount < 2 || latest.nextCount < 2 || latest.netMv === null) return 'Insufficient data';
  if (latest.netMv > TREND_THRESHOLD_MV) return 'Rising';
  if (latest.netMv < -TREND_THRESHOLD_MV) return 'Falling';
  return 'Stable';
}

export function dailyUsage({currentMa, nominalV, sunHours}) {
  const mah = currentMa == null ? null : currentMa * 24;
  return {mah,
    wh: mah === null || nominalV == null ? null : mah * nominalV / 1000,
    breakEven: mah === null || !sunHours ? null : mah / sunHours};
}

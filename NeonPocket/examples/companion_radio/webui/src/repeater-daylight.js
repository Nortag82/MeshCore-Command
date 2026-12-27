export const HOUR = 3600000;
export const DAY = 24 * HOUR;
const MINUTE = 60000;
const RAD = Math.PI / 180;

export function validTimeZone(timeZone) {
  if (!timeZone?.trim()) return false;
  try { new Intl.DateTimeFormat('en', {timeZone}); return true; }
  catch { return false; }
}

export function repeaterCalendar(timeZone) {
  const formatter = new Intl.DateTimeFormat('en-GB', {
    timeZone, year: 'numeric', month: 'numeric', day: 'numeric',
    hour: 'numeric', minute: 'numeric', second: 'numeric', hourCycle: 'h23'
  });

  // A wall-clock date is represented as a UTC date only for calendar arithmetic.
  function wallClock(time) {
    const {year, month, day, hour, minute, second} = Object.fromEntries(
      formatter.formatToParts(time).map(({type, value}) => [type, Number(value)]));
    return Date.UTC(year, month - 1, day, hour, minute, second);
  }
  const date = time => Math.floor(wallClock(time) / DAY) * DAY;

  function instant(day, minutes = 0) {
    const wall = day + minutes * MINUTE;
    const offsets = new Set([wall - DAY, wall, wall + DAY].map(time => wallClock(time) - time));
    const choices = [...offsets].map(offset => wall - offset).sort((a, b) => a - b);
    // Fall-back chooses the first occurrence. Spring-forward moves by the skipped interval.
    return choices.find(time => wallClock(time) === wall) ?? choices.find(time => wallClock(time) > wall);
  }
  return {date, instant};
}

function solarTimes(day, {lat, lon}) {
  const year = new Date(day).getUTCFullYear();
  const first = Date.UTC(year, 0, 1);
  // NOAA General Solar Position Calculations, evaluated at noon.
  // https://www.gml.noaa.gov/grad/solcalc/solareqns.PDF
  const gamma = 2 * Math.PI * (day - first) / (Date.UTC(year + 1, 0, 1) - first);
  const equation = 229.18 * (0.000075 + 0.001868 * Math.cos(gamma) - 0.032077 * Math.sin(gamma)
    - 0.014615 * Math.cos(2 * gamma) - 0.040849 * Math.sin(2 * gamma));
  const declination = 0.006918 - 0.399912 * Math.cos(gamma) + 0.070257 * Math.sin(gamma)
    - 0.006758 * Math.cos(2 * gamma) + 0.000907 * Math.sin(2 * gamma)
    - 0.002697 * Math.cos(3 * gamma) + 0.00148 * Math.sin(3 * gamma);
  const latRad = lat * RAD;
  const cosine = Math.cos(90.833 * RAD) / (Math.cos(latRad) * Math.cos(declination))
    - Math.tan(latRad) * Math.tan(declination);
  if (cosine > 1) return {polar: 'night'};
  if (cosine < -1) return {polar: 'day'};
  const noon = day + (720 - 4 * lon - equation) * MINUTE;
  const offset = 4 * Math.acos(cosine) / RAD * MINUTE;
  return {rise: noon - offset, set: noon + offset};
}

export function coordinates(lat, lon) {
  return Number.isFinite(lat) && Number.isFinite(lon) && Math.abs(lat) <= 90 && Math.abs(lon) <= 180
    ? {lat, lon} : null;
}

export function daylightDays(calendar, first, last, point, window) {
  const days = [];
  for (let date = first; date <= last; date += DAY) {
    const start = calendar.instant(date), end = calendar.instant(date + DAY);
    if (!(end > start)) continue;
    let times = null;
    if (window) {
      times = {rise:calendar.instant(date, window.start), set:calendar.instant(date, window.end)};
    } else if (point) {
      times = solarTimes(date, point);
      if (!times.polar) {
        // Move to the solar cycle belonging to this civil date near the date line.
        const solarDate = calendar.date((times.rise + times.set) / 2);
        if (solarDate !== date) times = solarTimes(date + (date - solarDate), point);
      }
    }
    days.push({date, start, end, ...times});
  }
  return days;
}

export function daylightIntervals(days, start, end) {
  return days.flatMap(day => {
    const from = day.polar === 'day' ? day.start : day.rise;
    const to = day.polar === 'day' ? day.end : day.set;
    if (!Number.isFinite(from) || !Number.isFinite(to) || to <= start || from >= end) return [];
    return [[Math.max(start, from), Math.min(end, to)]];
  }).sort((a, b) => a[0] - b[0]);
}

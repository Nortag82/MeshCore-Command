import {voltageRangeStart,voltageTracePaths} from './voltage-history.js';
import {DAY,HOUR,coordinates,daylightDays,daylightIntervals,repeaterCalendar,validTimeZone} from './repeater-daylight.js';
import {dailyRecovery,dailyUsage,morningTrend,voltageGapLimit,voltageSummary} from './battery-analysis.js';
import {integratePower,powerChannel} from './battery-power.js';

const svgNamespace = 'http://www.w3.org/2000/svg';
const reference = {timeZone:'Europe/London',capacity:10000,nominalV:3.7,currentMa:8,panelW:7,sunHours:6};
const numberFields = ['lat','lon','capacity','nominalV','currentMa','panelW','sunHours'];
const channelFields = ['batteryChannel','solarChannel','loadChannel'];
const roles = [['Battery','batteryChannel'], ['Solar input','solarChannel'], ['Device load','loadChannel']];
const $ = id => document.getElementById(id);
const node = (tag, value) => {
  const el = document.createElement(tag);
  if (value !== undefined) el.textContent = value;
  return el;
};
const rowText = (value, unit, decimals = 2) => value == null ? '—' : `${value.toFixed(decimals)} ${unit}`;
const signed = (value, unit) => value == null ? '—' : `${value > 0 ? '+' : value < 0 ? '−' : ''}${Math.abs(value)} ${unit}`;
const hours = ms => `${(ms / HOUR).toFixed(1)} h`;
const duration = ms => ms < HOUR ? `${Math.floor(ms / 60000)} min` : hours(ms);

function profile(entry, name) {
  const defaults = name.trim().toUpperCase() === 'HELENSBURGH-TEST01' ? reference : {};
  return {daylight:'advert', ...defaults, ...entry.batterySettings};
}

function timeOfDay(value) {
  if (!/^\d{2}:\d{2}$/.test(value ?? '')) return null;
  const [h,m] = value.split(':').map(Number);
  return h < 24 && m < 60 ? h * 60 + m : null;
}

function site(settings, advertised) {
  if (settings.daylight === 'coordinates') return coordinates(settings.lat, settings.lon);
  return settings.daylight === 'advert' ? advertised : null;
}

function settingsFrom(form) {
  const data = new FormData(form);
  const get = name => String(data.get(name) ?? '').trim();
  const number = name => get(name) === '' ? null : Number(get(name));
  const settings = {timeZone:get('timeZone'),daylight:get('daylight'),dayStart:get('dayStart'),dayEnd:get('dayEnd'),
    invertCurrent:data.has('invertCurrent')};
  if (settings.timeZone && !validTimeZone(settings.timeZone)) throw Error('Enter an IANA time zone such as Europe/London.');
  for (const name of [...numberFields, ...channelFields]) settings[name] = number(name);
  if (settings.daylight === 'coordinates' && !coordinates(settings.lat, settings.lon)) throw Error('Enter valid latitude and longitude.');
  if (settings.daylight === 'window') {
    const start = timeOfDay(settings.dayStart), end = timeOfDay(settings.dayEnd);
    if (start === null || end === null || end <= start) throw Error('Choose a daylight start and a later end on the same local day.');
  }
  const mapped = [settings.batteryChannel ?? 1, settings.solarChannel, settings.loadChannel].filter(value => value !== null);
  if (new Set(mapped).size < mapped.length) throw Error('Assign a separate telemetry channel to each role.');
  return settings;
}

function channelCatalog(entry) {
  const catalog = new Map();
  for (const [, ...channels] of entry.power ?? []) for (const [id,v,i,w] of channels) {
    const metrics = catalog.get(id) ?? [false,false,false];
    catalog.set(id, [v,i,w].map((value,index) => metrics[index] || value !== null));
  }
  for (const {channel,type} of entry.results?.telemetry?.data?.values ?? []) {
    const index = [116,117,128].indexOf(type);
    if (index < 0) continue;
    const metrics = catalog.get(channel) ?? [false,false,false];
    metrics[index] = true;
    catalog.set(channel, metrics);
  }
  return [...catalog.entries()].sort(([a],[b]) => a - b);
}

function displayChannelOptions(form, catalog, settings) {
  for (const name of channelFields) {
    const selected = settings[name] ?? '';
    const options = new Map(catalog.map(([id,metrics]) => [String(id), `Channel ${id} · ${['V','mA','W'].filter((_,i) => metrics[i]).join(', ')}`]));
    if (selected !== '' && !options.has(String(selected))) options.set(String(selected), `Channel ${selected} · no recent samples`);
    form.elements[name].replaceChildren(new Option(name === 'batteryChannel' ? 'Device voltage · channel 1' : 'Unassigned',''),
      ...[...options].map(([value,label]) => new Option(label,value)));
    form.elements[name].value = String(selected);
  }
  $('battery-available-channels').textContent = catalog.length ? 'Map each channel according to the sensor wiring. Battery current is positive into the battery.'
    : 'No power sensors have reported yet. Channel choices appear after telemetry is received.';
}

function metricList(root, values) {
  root.replaceChildren(...values.map(([label,value]) => {
    const item = node('div');
    item.append(node('dt', label), node('dd', value));
    return item;
  }));
}

function table(root, label, columns, rows) {
  const el = node('table'), head = el.createTHead().insertRow(), body = el.createTBody();
  el.setAttribute('aria-label', label);
  for (const column of columns) {
    const cell = node('th',column);
    cell.scope = 'col';
    head.append(cell);
  }
  for (const values of rows) {
    const row = body.insertRow();
    for (const value of values) {
      const cell = row.insertCell();
      if (typeof value === 'string') cell.textContent = value;
      else {
        cell.textContent = value.text;
        cell.title = value.title;
      }
    }
  }
  root.replaceChildren(el);
}

function svgElement(tag, attributes, label) {
  const element = document.createElementNS(svgNamespace, tag);
  for (const [name, value] of Object.entries(attributes)) element.setAttribute(name,value);
  if (label !== undefined) element.textContent = label;
  return element;
}

function drawChart(plot, points, start, now, gapLimit, daylight, zoned, selectedRange) {
  plot.replaceChildren();
  if (!points.length) {
    const empty = node('p','No voltage readings in this period.');
    empty.className = 'monitor-voltage-empty';
    plot.append(empty);
    return null;
  }
  const width = plot.clientWidth, height = plot.clientHeight;
  if (width < 120 || height < 100) return null;
  const values = points.map(([,v]) => v), low = Math.min(...values), high = Math.max(...values);
  const padding = Math.max((high - low) * .12, .03), min = Math.max(0, low - padding), max = high + padding;
  const svg = svgElement('svg', {viewBox:`0 0 ${width} ${height}`, role:'img', 'aria-label':'Battery voltage history'});
  const left = 62, right = width - 18, top = 15, bottom = height - 36;
  const x = time => left + (right - left) * (time - start) / (now - start);
  const y = volts => top + (bottom - top) * (max - volts) / (max - min);
  for (const [from,to] of daylight) svg.append(svgElement('rect', {x:x(from),y:top,width:x(to)-x(from),height:bottom-top,class:'battery-daylight'}));
  for (let i=0; i<=4; i++) {
    const volts = max - (max - min) * i / 4;
    svg.append(svgElement('line',{x1:left,x2:right,y1:y(volts),y2:y(volts),class:'monitor-voltage-grid'}));
    svg.append(svgElement('text',{x:left-8,y:y(volts)+4,'text-anchor':'end'}, `${volts.toFixed(2)} V`));
  }
  const ticks = width < 560 ? 2 : 4;
  const axisFormat = new Intl.DateTimeFormat(undefined,{timeZone:zoned,month:'short',day:'numeric',
    ...(selectedRange === '1' && width >= 460 ? {hour:'numeric',minute:'2-digit'} : {})});
  for (let i=0; i<=ticks; i++) {
    const time = start + (now - start) * i / ticks, offset=x(time);
    svg.append(svgElement('line',{x1:offset,x2:offset,y1:top,y2:bottom,class:'monitor-voltage-grid'}));
    svg.append(svgElement('text',{x:offset,y:bottom+21,'text-anchor':i===0?'start':i===ticks?'end':'middle'},axisFormat.format(time)));
  }
  const {solid,gaps} = voltageTracePaths(points.map(([time,voltage]) => ({time,x:x(time),y:y(voltage)})), gapLimit);
  if (gaps) svg.append(svgElement('path',{d:gaps,class:'monitor-voltage-gap'}));
  if (solid) svg.append(svgElement('path',{d:solid,class:'monitor-voltage-line'}));
  const format = new Intl.DateTimeFormat(undefined,{timeZone:zoned,dateStyle:'medium',timeStyle:'short'});
  for (const [time,voltage] of points) {
    const label = `${format.format(time)} · ${voltage.toFixed(2)} V · ${zoned}`;
    const dot = svgElement('circle',{cx:x(time),cy:y(voltage),r:points.length>250?1.5:3,class:'monitor-voltage-dot'});
    dot.append(svgElement('title',{},label));
    dot.addEventListener('click', () => {$('battery-point-reading').textContent=label;});
    svg.append(dot);
  }
  plot.append(svg);
  return `${low.toFixed(2)}–${high.toFixed(2)} V`;
}

function showRecovery(rows, timeZone, hasDaylight) {
  const root = $('battery-mornings');
  const note = $('battery-mornings-note');
  note.textContent = `24-hour change compares the latest reading for each date (${timeZone}) with the closest reading to 24 hours earlier, within two hours of that target.`;
  note.textContent += hasDaylight
    ? ' Pre-sunrise voltage is the median in the hour before sunrise or the configured daylight start. Voltage also varies with load, temperature and battery recovery.'
    : ' Set the repeater location or daylight window to see sunrise and daylight measurements.';
  const stamp = new Intl.DateTimeFormat(undefined,{timeZone,dateStyle:'short',timeStyle:'short'});
  const change = value => {
    if (!value) return '—';
    const reading = ([time,v]) => `${stamp.format(time)} · ${v.toFixed(2)} V`;
    const sign = value.mv > 0 ? '+' : value.mv < 0 ? '−' : '';
    return {text:`${sign}${(Math.abs(value.mv) / 1000).toFixed(2)} V`,
      title:`${reading(value.previous)} → ${reading(value.current)} · ${hours(value.current[0] - value.previous[0])} elapsed · ${timeZone}`};
  };
  const volts = value => value === null ? 'Not enough data' : value.toFixed(2);
  const quality = day => {
    const flags = [];
    if (day.pending) flags.push('Incomplete');
    if (!day.morningCount || !day.nextCount || !day.peakCount) flags.push('Not enough data');
    if ([day.morningCount,day.nextCount,day.peakCount].includes(1)) flags.push('Sparse');
    return flags.join(' · ') || 'Morning and daylight observed';
  };
  const columns = ['Date','24-hour change'];
  if (hasDaylight) columns.push('Pre-sunrise V','Daytime peak V','Daylight rise (mV)','Next pre-sunrise V','Net change (mV)','Data quality');
  table(root,'Daily battery recovery',columns,[...rows].reverse().map(day => {
    const values = [dayLabel(day.date),change(day.dayChange)];
    if (hasDaylight) values.push(volts(day.morning),volts(day.peak),signed(day.riseMv,'mV'),
      volts(day.nextMorning),signed(day.netMv,'mV'),quality(day));
    return values;
  }));
}

const dayLabel = date => new Date(date).toLocaleDateString(undefined,{timeZone:'UTC',day:'numeric',month:'short',year:'numeric'});

function showUsage(settings) {
  const {mah,wh,breakEven} = dailyUsage(settings);
  metricList($('battery-usage'),[
    ['Device assumptions', `${rowText(settings.capacity,'mAh',0)} capacity · ${rowText(settings.nominalV,'V',1)} nominal · ${rowText(settings.panelW,'W',1)} panel rating`],
    ['Estimated daily use', mah === null ? 'Set an assumed average draw' : `${settings.currentMa} mA × 24 h = ${Number(mah.toFixed(1))} mAh/day`],
    ['Estimated daily energy', wh === null ? 'Set nominal voltage and draw' : `${Number(mah.toFixed(1))} mAh × ${settings.nominalV} V ÷ 1000 = ${wh.toFixed(2)} Wh/day`],
    ['Break-even charging current', breakEven === null ? 'Set productive daylight hours and draw' : `${Number(mah.toFixed(1))} mAh ÷ ${settings.sunHours} h = ${Number(breakEven.toFixed(1))} mA`]
  ]);
}

function showPower(settings, records, days, gapLimit, zoned, now) {
  const root = $('battery-power-history'), note = $('battery-sensors-note');
  const configured = roles.filter(([,key]) => settings[key] != null);
  const series = new Map(configured.map(([role,key]) => [role,powerChannel(records,settings[key],key==='batteryChannel' && settings.invertCurrent)]));
  const battery = series.get('Battery') ?? [], solar = series.get('Solar input') ?? [];
  const hasBattery = battery.some(sample => sample.current !== null);
  const hasSolar = solar.some(sample => sample.power !== null || sample.current !== null);
  const notes = [];
  if (!hasBattery && !hasSolar) notes.push('Current sensor needed to measure solar input and battery charging.');
  else {
    if (!hasBattery) notes.push('Battery net current needs a mapped battery sensor.');
    if (!hasSolar) notes.push('Solar input needs a separate mapped panel-side sensor.');
  }
  if (hasBattery || hasSolar) notes.push(`Totals cover sampled intervals up to ${duration(gapLimit)} apart. Solar Wh is panel-side energy. Battery charge uses signed net current.`);
  if ((hasBattery || hasSolar) && !zoned) notes.push('Set the repeater time zone to show daily totals.');
  note.textContent = notes.join(' ');
  const format = new Intl.DateTimeFormat(undefined,{timeZone:zoned || 'UTC',dateStyle:'medium',timeStyle:'short'});
  metricList($('battery-sensors'),[...series].map(([role,samples]) => {
    const last = samples.filter(sample => [sample.volts,sample.current,sample.power].some(value => value !== null)).at(-1);
    if (!last) return [role,'No sensor readings'];
    const current = role === 'Battery' ? signed(last.current === null ? null : Math.round(last.current),'mA') : rowText(last.current,'mA',0);
    return [role, `${rowText(last.volts,'V')} · ${current} · ${rowText(last.power,'W')} · ${format.format(last.time)} (${zoned || 'UTC'}${now-last.time>=DAY?' · stale':''})`];
  }));
  if (!zoned || !(hasBattery || hasSolar)) { root.replaceChildren(); return; }
  const batteryColumns = ['Charge in (mAh)','Charge out (mAh)','Net (mAh)','Battery coverage'];
  const solarColumns = ['Solar input (Wh)','Solar coverage'];
  const coverage = (total,day) => total ? `${hours(total.coverage)} of ${hours(day.end-day.start)}${total.partial?' · partial':''}` : 'No sampled interval';
  const rows = [...days].reverse().map(day => {
    const input = integratePower(solar,'power',day.start,day.end,gapLimit);
    const net = integratePower(battery,'current',day.start,day.end,gapLimit);
    return [dayLabel(day.date),
      ...(hasSolar ? [input ? input.positive.toFixed(2) : '—',coverage(input,day)] : []),
      ...(hasBattery ? [net ? net.positive.toFixed(1) : '—',net ? net.negative.toFixed(1) : '—',
        net ? signed(Number(net.net.toFixed(1)),'mAh') : '—',coverage(net,day)] : [])];
  });
  table(root,'Daily measured power',['Date',...(hasSolar?solarColumns:[]),...(hasBattery?batteryColumns:[])],rows);
}

export function createVoltageViewer({save, getLocation, getInterval}) {
  const dialog = $('monitor-voltage-dialog'), range = $('monitor-voltage-range'), plot = $('monitor-voltage-plot');
  const form = $('battery-settings-form');
  let active, refreshTimer, lastRender;

  function draw() {
    if (!dialog.open || !active) return;
    const {entry, name} = active, now = Date.now(), start = voltageRangeStart(range.value,now);
    const settings = profile(entry,name);
    const interval = getInterval(entry);
    const gapLimit = voltageGapLimit(interval);
    const tz = validTimeZone(settings.timeZone) ? settings.timeZone : '';
    const calendar = repeaterCalendar(tz || 'UTC');
    const first = calendar.date(start), today = calendar.date(now);
    const point = site(settings,getLocation(entry));
    const window = settings.daylight === 'window' ? {start:timeOfDay(settings.dayStart),end:timeOfDay(settings.dayEnd)} : null;
    const hasDaylight = Boolean(tz && (point || (window && window.start !== null && window.end > window.start)));
    const days = daylightDays(calendar,first-DAY,today+DAY,hasDaylight?point:null,hasDaylight?window:null);
    const samples = settings.batteryChannel == null || settings.batteryChannel === 1 ? (entry.voltage ?? [])
      : powerChannel(entry.power ?? [],settings.batteryChannel).filter(sample => sample.volts !== null).map(sample => [sample.time,sample.volts]);
    const summary = voltageSummary(samples,start,now,gapLimit);
    const rows = dailyRecovery(samples,days,now);
    const format = new Intl.DateTimeFormat(undefined,{timeZone:tz||'UTC',dateStyle:'medium',timeStyle:'short'});
    const comparison = value => value ? `${signed(value.mv,'mV')} over ${hours(value.elapsed)}` : 'Insufficient data';
    const plotRange = drawChart(plot,summary.points,start,now,gapLimit,hasDaylight?daylightIntervals(days,start,now):[],tz||'UTC',range.value);
    metricList($('monitor-voltage-summary'),[
      [`Latest battery voltage · channel ${settings.batteryChannel ?? 1}`, summary.latest ? `${summary.latest[1].toFixed(2)} V · ${format.format(summary.latest[0])} ${tz||'UTC'} · ${duration(now-summary.latest[0])} ago${summary.stale?' · stale':''}` : 'No voltage reading'],
      ['24-hour change',comparison(summary.day)],['7-day change',comparison(summary.week)],
      ['Morning-to-morning',hasDaylight?morningTrend(rows,today,summary.stale):'Insufficient data'],
      ['Selected voltage range',plotRange??'—'],['Coverage', `${summary.points.length} readings · ${summary.gaps.length} significant ${summary.gaps.length===1?'gap':'gaps'}${summary.gaps.length?` · longest ${duration(Math.max(...summary.gaps.map(([a,b])=>b-a)))}`:''}`]
    ]);
    $('battery-chart-legend').textContent = `${hasDaylight?'Daylight is shaded · ':''}${tz||'UTC'} · Dashed lines connect readings across gaps longer than ${duration(gapLimit)}. Voltage comparisons use a baseline within 2 h of the target and a latest reading less than 24 h old. Morning trend uses two consecutive mornings with at least two readings each and a ±20 mV stable band.`;
    showRecovery(rows.filter(day => day.date >= first),tz || 'UTC',hasDaylight);
    showUsage(settings);
    showPower(settings,entry.power ?? [],days.filter(day=>day.date>=first && day.date<=today),Math.min(2*HOUR,gapLimit),tz,now);
    if (lastRender?.power !== entry.power) {
      const current = Object.fromEntries(channelFields.map(key=>[key,form.elements[key].value]));
      displayChannelOptions(form,channelCatalog(entry),current);
    }
    lastRender = {voltage:entry.voltage,power:entry.power,settings:entry.batterySettings,interval};
  }

  function visibleFields() {
    const source = form.elements.daylight.value;
    for (const key of ['lat','lon','dayStart','dayEnd']) {
      const input = form.elements[key];
      const visible = ['lat','lon'].includes(key) ? source === 'coordinates' : source === 'window';
      input.disabled = !visible;
      input.closest('label').hidden = !visible;
    }
  }

  form.elements.daylight.addEventListener('change',visibleFields);
  $('battery-open-settings').addEventListener('click', () => {
    const details = $('battery-settings');
    details.open = true;
    details.scrollIntoView({block:'start'});
    form.elements.timeZone.focus({preventScroll:true});
  });
  form.addEventListener('submit',event => {
    event.preventDefault();
    if (!active) return;
    const status = $('battery-settings-status');
    try {
      const settings = settingsFrom(form);
      const previous = active.entry.batterySettings;
      active.entry.batterySettings = settings;
      if (!save()) { active.entry.batterySettings = previous; throw Error('Settings could not be saved on this device.'); }
      status.textContent = 'Settings saved on this device.';
      $('battery-point-reading').textContent = '';
      draw();
    } catch(error) { status.textContent = error.message; }
  });
  new ResizeObserver(draw).observe(plot);
  range.addEventListener('change', () => {$('battery-point-reading').textContent='';draw();});
  dialog.addEventListener('close', () => {clearInterval(refreshTimer); active=null;lastRender=null;});

  return {
    open(entry,name) {
      active = {entry,name};
      range.value = '7';
      const settings = profile(entry,name);
      form.reset();
      for (const key of [...numberFields,'daylight','dayStart','dayEnd','timeZone']) form.elements[key].value=settings[key]??'';
      form.elements.invertCurrent.checked = Boolean(settings.invertCurrent);
      displayChannelOptions(form,channelCatalog(entry),settings);
      visibleFields();
      $('battery-settings').open = false;
      $('battery-settings-status').textContent = '';
      $('battery-point-reading').textContent = '';
      $('monitor-voltage-title').textContent = `${name} · Battery & Solar`;
      dialog.showModal();
      dialog.scrollTop = 0;
      refreshTimer = setInterval(draw,60000);
      draw();
    },
    update(entries) {
      if (!dialog.open || !active) return;
      if (!entries.includes(active.entry)) dialog.close();
      else if (!lastRender || active.entry.voltage !== lastRender.voltage || active.entry.power !== lastRender.power ||
        active.entry.batterySettings !== lastRender.settings || getInterval(active.entry) !== lastRender.interval) draw();
    }
  };
}

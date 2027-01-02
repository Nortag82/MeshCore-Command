import {sendFloodMessage} from './flood-message.js';
import {requestFloodTelemetry} from './telemetry-request.js';
import {tracePathFor,formatContactRole,matchesContact} from './contacts.js';
import {decodeTelemetry,estimateSingleCell,renderTelemetry} from './telemetry.js';
import {pruneVoltageHistory,addVoltageReading,deviceVoltage,voltageGraphGeometry,voltageTracePaths} from './voltage-history.js';
import {createVoltageViewer} from './monitor-voltage-viewer.js';
import {appendPowerReading,powerHistory} from './battery-power.js';
import {coordinates} from './repeater-daylight.js';
import {STALE_AFTER,batteryVoltageWarning,voltageChange,voltageGapLimit} from './battery-analysis.js';
export function createMonitoring({state,getConnection,exclusive,hex,Constants,addMessage,persistHistory,renderMessages,toast,readRepeaterClock,onChange=()=>{}}) {
 const $=id=>document.getElementById(id),actions=['ping','trace','telemetry'];let node='',entries=[],busy=false,globalSchedule={enabled:false,interval:30,next:{}};
 const retryDelay = 180000, maxRetries = 3;
 let runningTelemetry = null, nextRegularCheck = 0;
 const voltageViewer = createVoltageViewer({
  save: () => save(),
  getLocation(entry) {
   const contact = state.contacts.find(item => hex(item.publicKey) === entry.key);
   if (!contact?.advLat && !contact?.advLon) return null;
   return coordinates(contact.advLat / 1e6, contact.advLon / 1e6);
  },
  getInterval: telemetryInterval
 });
 function telemetryInterval(entry) {
  return globalSchedule.enabled && entry.enabled.telemetry ? Math.min(globalSchedule.interval, entry.interval)
    : globalSchedule.enabled ? globalSchedule.interval : entry.interval;
 }
 const staleAfter = 13 * 60 * 60 * 1000;
 let expandedNode = '', nextStaleAt = Infinity;
 const keyOf=c=>hex(c.publicKey),storage=()=>`meshcore-monitor-v1:${node}`,globalStorage=()=>`meshcore-monitor-global-v1:${node}`;const expandedSchedules=new Set(),expandedClocks=new Set();
 function load(){const current=state.self?.publicKey?hex(state.self.publicKey):'';if(current===node)return;node=current;entries=[];expandedNode='';expandedSchedules.clear();expandedClocks.clear();globalSchedule={enabled:false,interval:30,next:{}};if(!node)return;try{const saved=JSON.parse(localStorage.getItem(globalStorage())||'null');if(saved&&typeof saved==='object'&&[5,15,30,60,180,360].includes(saved.interval)&&saved.next&&typeof saved.next==='object'&&!Array.isArray(saved.next)){globalSchedule={enabled:saved.enabled===true,interval:saved.interval,next:Object.fromEntries(Object.entries(saved.next).filter(([k,v])=>/^[0-9a-f]{64}$/.test(k)&&Number.isFinite(v)))} } }catch{}$('monitor-global-enabled').checked=globalSchedule.enabled;$('monitor-global-interval').value=String(globalSchedule.interval);$('monitor-global-status').textContent=globalSchedule.enabled?`Global telemetry runs every ${globalSchedule.interval} minutes.`:'Global telemetry is off.';try{const data=JSON.parse(localStorage.getItem(storage())||'[]');if(Array.isArray(data))entries=data.filter(e=>e&&/^[0-9a-f]{64}$/.test(e.key)).slice(0,100).map(e=>({key:e.key,interval:[5,15,30,60,180,360].includes(e.interval)?e.interval:30,enabled:Object.fromEntries(actions.map(a=>[a,!!e.enabled?.[a]])),next:Object.fromEntries(actions.map(a=>[a,Number.isFinite(e.next?.[a])?e.next[a]:0])),results:e.results&&typeof e.results==='object'?e.results:{},lastContact:e.lastContact,telemetryRetry:loadTelemetryRetry(e.telemetryRetry),batterySettings:e.batterySettings,power:loadPower(e),clock:e.clock&&typeof e.clock==='object'?e.clock:null,voltage:pruneVoltageHistory(Array.isArray(e.voltage)?e.voltage:addVoltageReading([],e.results?.telemetry?.data,e.results?.telemetry?.dataTime||e.results?.telemetry?.time||0),Date.now(),true)}))}catch{}}
 function loadTelemetryRetry(retry) {
  if (Number.isFinite(retry?.due) && Number.isInteger(retry.attempt) &&
      retry.attempt >= 1 && retry.attempt <= maxRetries && ['manual','node','global'].includes(retry.source)) return retry;
  return null;
 }
 function retryLabel(entry) {
  const retry = entry.telemetryRetry;
  if (retry) {
   if (runningTelemetry === entry) return `Retry ${retry.attempt}/${maxRetries} running…`;
   const time = new Date(retry.due).toLocaleTimeString([], {hour:'2-digit',minute:'2-digit'});
   return retry.due > Date.now() ? `Retry ${retry.attempt}/${maxRetries} at ${time}`
     : `Retry ${retry.attempt}/${maxRetries} waiting to run`;
  }
  return entry.results.telemetry?.retriesExhausted ? `Failed after ${maxRetries} retries` : '';
 }
 function loadPower(entry) {
  const now = Date.now();
  if (Array.isArray(entry.power)) return powerHistory(entry.power, now);
  const previous = entry.results?.telemetry;
  const time = previous?.dataTime || previous?.time;
  return time > 0 && time <= now && previous?.data
   ? powerHistory(appendPowerReading([],previous.data,time),now) : [];
 }
 function save(){try{localStorage.setItem(storage(),JSON.stringify(entries));onChange();return true}catch{$('monitor-status').textContent='Could not save monitoring settings on this PC.';return false}}
 function saveGlobal(){try{localStorage.setItem(globalStorage(),JSON.stringify(globalSchedule));return true}catch{$('monitor-global-status').textContent='Could not save global telemetry schedule on this PC.';return false}}
 $('monitor-global-save').onclick=()=>{load();if(!node){$('monitor-global-status').textContent='Connect a radio before saving a global schedule.';return}const interval=Number($('monitor-global-interval').value);if(![5,15,30,60,180,360].includes(interval))return;const old=globalSchedule,enabled=$('monitor-global-enabled').checked,now=Date.now(),next={};if(enabled)entries.forEach((e,i)=>{next[e.key]=now+interval*60000+i*15000});globalSchedule={enabled,interval,next};if(!saveGlobal()){globalSchedule=old;return}$('monitor-global-status').textContent=enabled?`Global telemetry enabled for ${entries.length} monitored node(s), every ${interval} minutes. Newly added nodes are included.`:'Global telemetry is off.'};
 function contacts(){return state.contacts.filter(c=>c.type===1||c.type===2)}
 async function savePassword(key,password){const r=await fetch('/api/repeater-credential',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({action:'save',key,password})});if(!r.ok)throw Error('Windows Credential Manager is unavailable.');}
 async function getPassword(key){const r=await fetch('/api/repeater-credential',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({action:'get',key})});if(!r.ok)throw Error('Windows Credential Manager is unavailable.');return (await r.json()).password||'';}
 function askPassword(name){return new Promise(resolve=>{const d=$('monitor-password-dialog'),input=$('monitor-password');input.value='';$('monitor-password-error').textContent='';$('monitor-password-question').textContent=`Enter the admin password for ${name}, or add it without a password.`;let done=false;const finish=v=>{if(done)return;done=true;d.close();input.value='';resolve(v)};$('monitor-password-confirm').onclick=()=>{if(!input.value){$('monitor-password-error').textContent='Enter a password or choose Add without password.';return}finish(input.value)};$('monitor-password-skip').onclick=()=>finish('');$('monitor-password-cancel').onclick=()=>finish(null);d.oncancel=e=>{e.preventDefault();finish(null)};d.showModal();input.focus()})}
 const el=(tag,cls,value)=>{const x=document.createElement(tag);if(cls)x.className=cls;if(value!==undefined)x.textContent=value;return x};
 function voltageChart(entry, name) {
  const gapLimit = voltageGapLimit(telemetryInterval(entry));
  const graph = voltageGraphGeometry(entry.voltage, Date.now(), gapLimit);
  const button = el('button', 'monitor-voltage-open monitor-sparkline');
  button.type = 'button';
  button.title = 'Open Battery & Solar';
  button.setAttribute('aria-label', `Open Battery & Solar for ${name}`);
  button.onclick = () => voltageViewer.open(entry, name);
  if (!graph.points.length) {
   button.textContent = 'Open history';
   return button;
  }
  const ns = 'http://www.w3.org/2000/svg';
  const svg = document.createElementNS(ns, 'svg');
  svg.setAttribute('viewBox', '25 5 270 66');
  svg.setAttribute('preserveAspectRatio', 'none');
  svg.setAttribute('aria-hidden', 'true');
  const {solid,gaps} = voltageTracePaths(graph.points, gapLimit);
  for (const [path, name] of [[gaps,'monitor-voltage-gap'],[solid,'monitor-voltage-line']]) {
   if (!path) continue;
   const line = document.createElementNS(ns, 'path');
   line.setAttribute('class', name);
   line.setAttribute('d', path);
   svg.append(line);
  }
  if (graph.points.length === 1) {
   const dot = document.createElementNS(ns, 'circle'), [point] = graph.points;
   dot.setAttribute('cx', point.x);
   dot.setAttribute('cy', point.y);
   dot.setAttribute('r', '4');
   dot.setAttribute('class', 'monitor-voltage-dot');
   svg.append(dot);
  }
  button.append(svg);
  return button;
 }

 function lastContactTime(entry, contact, now) {
  const {ping, trace, telemetry} = entry.results;
  const candidates = [entry.lastContact, contact?.lastAdvert * 1000, entry.clock?.readAt];
  if (ping?.text?.startsWith('Delivered ·') || ping?.text?.startsWith('Direct repeater trace replied')) candidates.push(ping.time);
  if (trace?.text?.startsWith('Trace replied')) candidates.push(trace.time);
  if (telemetry?.data) candidates.push(telemetry.dataTime || telemetry.time);
  return Math.max(0, ...candidates.filter(time => Number.isFinite(time) && time > 0 && time <= now));
 }

 function render() {
  load();
  voltageViewer.update(entries);
  const select = $('monitor-select'), old = select.value, query = $('monitor-search').value;
  const known = new Map(contacts().map(contact => [keyOf(contact), contact]));
  const available = [...known.values()].filter(c => !entries.some(e => e.key === keyOf(c)) && matchesContact(c, query, hex));
  select.replaceChildren(new Option(available.length ? 'Choose a contact or repeater' : 'No matching available nodes', ''));
  for (const c of available) select.add(new Option(`${c.advName || 'Unnamed'} · ${formatContactRole(c.type)} · ${keyOf(c).slice(0, 8)}`, keyOf(c)));
  if ([...select.options].some(o => o.value === old)) select.value = old;

  const root = $('monitor-nodes');
  const scrollTop = root.scrollTop;
  root.replaceChildren();
  nextStaleAt = Infinity;
  if (!entries.length) {
   root.append(el('p', 'empty-state', 'Add a contact or repeater to get started.'));
   return;
  }
  const table = el('table', 'monitor-table'), head = table.createTHead().insertRow(), body = table.createTBody();
  table.setAttribute('aria-label', 'Monitored nodes');
  const columns = ['Node', 'Voltage', '7-day trend', 'Temperature', 'Last telemetry', 'Actions'];
  for (const label of columns) {
   const heading = el('th', '', label);
   heading.scope = 'col';
   head.append(heading);
  }

  let openDetails;
  let openButton;
  const now = Date.now();
  const recentFirst = entries.map(entry => ({
   entry,
   contact: known.get(entry.key),
   lastContact: lastContactTime(entry, known.get(entry.key), now)
  })).sort((a, b) => b.lastContact - a.lastContact);
  for (const {entry, contact, lastContact} of recentFirst) {
   const name = contact?.advName || `Unavailable node ${entry.key.slice(0, 8)}`;
   const row = body.insertRow(), identity = el('th', 'monitor-table-identity');
   identity.scope = 'row';
   identity.append(el('strong', '', name), el('small', 'monitor-subtitle', contact
    ? `${formatContactRole(contact.type)} · ${entry.key.slice(0, 8)}`
    : 'Not in radio contacts · checks paused'));
   row.append(identity);
   const telemetry = entry.results.telemetry, voltage = deviceVoltage(telemetry?.data);
   const time = telemetry?.data && (telemetry.dataTime || telemetry.time);
   const voltageCell = row.insertCell();
   voltageCell.textContent = voltage === null ? '—' : `${voltage.toFixed(2)} V`;
   const percent = estimateSingleCell(voltage);
   if (percent !== null) {
    const estimate = el('span', '', ` · ~${percent}%`);
    estimate.title = 'Estimated charge for a single Li-ion cell';
    voltageCell.append(estimate);
   }
   const latestVoltage = entry.voltage?.at(-1);
   if (latestVoltage && now < latestVoltage[0] + STALE_AFTER) {
    const change = voltageChange(entry.voltage, latestVoltage);
    if (change?.mv) {
     const rising = change.mv > 0;
     const arrow = el('span', rising ? 'monitor-voltage-arrow up' : 'monitor-voltage-arrow down');
     const signedVolts = `${rising ? '+' : '−'}${(Math.abs(change.mv) / 1000).toFixed(2)} V`;
     arrow.append(el('span', 'monitor-arrow-glyph', rising ? '↑' : '↓'), el('span', '', signedVolts));
     arrow.title = `Voltage ${rising ? 'rose' : 'fell'} by ${Math.abs(change.mv)} mV over ${(change.elapsed / 3600000).toFixed(1)} h`;
     arrow.setAttribute('role', 'img');
     arrow.setAttribute('aria-label', arrow.title);
     voltageCell.append(arrow);
     nextStaleAt = Math.min(nextStaleAt, latestVoltage[0] + STALE_AFTER);
    }
   }
   const warning = batteryVoltageWarning(voltage, time, now);
   if (warning) {
    const label = warning.stale ? (warning.critical ? 'Last reading critical' : 'Last reading low')
      : (warning.critical ? 'Shutdown risk' : 'Low voltage');
    const badge = el('small', `monitor-battery-warning ${warning.stale ? 'stale' : warning.critical ? 'critical' : 'low'}`, label);
    badge.title = warning.stale ? 'The voltage reading is at least 24 hours old.'
      : warning.critical ? 'Reported voltage is at or below 3.30 V. Actual cutoff depends on the board, firmware and battery.'
        : 'Reported voltage is at or below 3.50 V, the monitoring threshold for a single Li-ion cell.';
    voltageCell.append(badge);
    if (!warning.stale) nextStaleAt = Math.min(nextStaleAt, time + STALE_AFTER);
   }
   const trend = row.insertCell();
   if (contact?.type === 2 || entry.voltage?.length) trend.append(voltageChart(entry, name));
   else trend.textContent = '—';
   const temperature = telemetry?.data?.values?.find(v => v.channel === 1 && v.type === 103);
   row.insertCell().textContent = temperature?.value || '—';
   if (lastContact && now - lastContact > staleAfter) {
    row.classList.add('monitor-stale');
    identity.append(el('small', 'monitor-stale-label', 'No contact in over 13 hours'));
   } else if (lastContact) {
    nextStaleAt = Math.min(nextStaleAt, lastContact + staleAfter + 1);
   }
   const reading = row.insertCell();
   reading.textContent = time ? new Date(time).toLocaleString([], {dateStyle: 'short', timeStyle: 'short'}) : 'No reading';
   const telemetryStatus = retryLabel(entry) || (telemetry?.text === 'Checking…' && runningTelemetry === entry ? 'Checking…'
     : telemetry?.text?.startsWith('Unavailable:') ? 'Last check failed' : '');
   if (telemetryStatus) reading.append(el('small', 'monitor-subtitle', telemetryStatus));
   if (entry.telemetryRetry?.due > now) nextStaleAt = Math.min(nextStaleAt,entry.telemetryRetry.due);

   const toggle = el('button', 'secondary-button', 'Details');
   toggle.type = 'button';
   toggle.setAttribute('aria-label', `Details for ${name}`);
   const detailRow = body.insertRow(), detailCell = detailRow.insertCell();
   detailRow.id = `monitor-details-${entry.key}`;
   detailRow.className = 'monitor-detail-row';
   detailCell.colSpan = columns.length;
   detailRow.hidden = expandedNode !== entry.key;
   toggle.setAttribute('aria-controls', detailRow.id);
   toggle.setAttribute('aria-expanded', String(!detailRow.hidden));
   row.insertCell().append(toggle);
   if (!detailRow.hidden) {
    openDetails = detailRow;
    openButton = toggle;
    detailCell.append(nodeDetails(entry, contact, name));
   }
   toggle.onclick = () => {
    const show = detailRow.hidden;
    if (openDetails) {
     openDetails.hidden = true;
     openButton.setAttribute('aria-expanded', 'false');
    }
    expandedNode = show ? entry.key : '';
    openDetails = show ? detailRow : null;
    openButton = show ? toggle : null;
    if (show) {
     detailCell.replaceChildren(nodeDetails(entry, contact, name));
     detailRow.hidden = false;
     toggle.setAttribute('aria-expanded', 'true');
    }
   };
  }
  root.append(table);
  root.scrollTop = scrollTop;
 }

 function nodeDetails(entry, c, name) {
   const card = el('div', 'monitor-node');
   const remove = el('button', 'secondary-button', 'Remove');
   remove.type = 'button';
   remove.setAttribute('aria-label', `Remove ${name}`);
   remove.onclick = () => {
    entries = entries.filter(e => e !== entry);
    expandedNode = '';
    expandedSchedules.delete(entry.key);
    expandedClocks.delete(entry.key);
    save();
    render();
   };
   const results=el('div','monitor-results');
   for(const action of actions){
    const r=entry.results[action],box=el('div','monitor-result'),heading=el('span','monitor-result-label',action[0].toUpperCase()+action.slice(1));let text=r?.text||'No result';
    if(action==='ping'){const m=/Direct repeater trace replied in (\d+ ms) · SNR ([^ ]+ dB)/.exec(text);if(m)text=`${m[1]} · ${m[2]}`}
    if(action==='trace'){const m=/Trace replied · (\d+) reported hop\(s\) · last SNR ([^;]+)/.exec(text);if(m)text=`${m[1]} hops · ${m[2]}`}
    if(text.startsWith('Unavailable:'))text='Unavailable';
    if(action==='telemetry'){
     const readingTime=r?.data?(r.dataTime||r.time):null;
     box.append(heading,el('strong','monitor-result-value',readingTime?new Date(readingTime).toLocaleString():'No reading'));
     const status=retryLabel(entry);
     if(status)box.append(el('small','monitor-result-time',status));
     if(r?.text==='Checking…' && runningTelemetry===entry && !status)box.append(el('small','monitor-result-time','Checking…'));
     else if(r?.text?.startsWith('Unavailable:')){const detail=el('details','monitor-result-detail'),summary=el('summary','','Last request failed');detail.append(summary,el('span','',r.text));box.append(detail)}
     else if(r?.text && r.text!=='Checking…')box.append(el('small','monitor-result-time',r.text));
    }else{
     box.append(heading,el('strong','monitor-result-value',text));
     if(r){const stamp=el('small','monitor-result-time',new Date(r.time).toLocaleString());box.append(stamp);if(text!==r.text){const detail=el('details','monitor-result-detail'),summary=el('summary','','Details');detail.append(summary,el('span','',r.text));box.append(detail)}}
    }results.append(box);
   }card.append(results);
   if(entry.results.telemetry?.data){const previous=entry.results.telemetry,telemetry=el('section','monitor-telemetry'),heading=el('div','monitor-section-head');heading.append(el('h4','','Telemetry'));const view=el('div');renderTelemetry(view,previous.data,{compact:true});telemetry.append(heading,view);card.append(telemetry)}
   if(c?.type===2){
    const auth=el('details','monitor-password-control'),authSummary=el('summary','','Repeater password'),input=el('input'),button=el('button','secondary-button','Save password'),status=el('p','quiet');input.type='password';input.autocomplete='new-password';input.placeholder='Admin password';input.setAttribute('aria-label',`Admin password for ${c.advName||'repeater'}`);button.type='button';button.onclick=async()=>{if(!input.value){status.textContent='Enter a password.';return}button.disabled=true;try{await savePassword(entry.key,input.value);input.value='';status.textContent='Saved securely in Windows Credential Manager.'}catch(e){status.textContent=e.message}finally{button.disabled=false}};auth.append(authSummary,input,button,status);card.append(auth);
    const clock=el('section','monitor-clock'),details=el('details','monitor-clock-details'),summary=el('summary','monitor-clock-summary'),buttons=el('div','monitor-actions');
    summary.append(el('span','monitor-clock-label','Repeater time'),el('strong','monitor-clock-value',entry.clock?.value||'Not read'));
    const clockStatus=entry.clock?.status||'',clockIssue=clockStatus.startsWith('Sync not confirmed')?'Sync not confirmed':clockStatus.startsWith('Time unavailable')?'Time unavailable':clockStatus.startsWith('Sending PC time')?'Syncing…':clockStatus.startsWith('Reading repeater time')?'Reading…':'';if(clockIssue)summary.append(el('span','monitor-clock-badge',clockIssue));
    details.open=expandedClocks.has(entry.key);summary.addEventListener('click',()=>{if(details.open)expandedClocks.delete(entry.key);else expandedClocks.add(entry.key)});details.append(summary);
    if(entry.clock?.readAt)details.append(el('small','monitor-result-time',`Read ${new Date(entry.clock.readAt).toLocaleString()}`));
    const read=el('button','secondary-button','Read time'),sync=el('button','secondary-button','Sync to PC');for(const button of [read,sync]){button.type='button';button.disabled=busy||!state.connected;buttons.append(button)}read.onclick=()=>void runClock(entry,false);sync.onclick=()=>{if(confirm(`Set ${c.advName||'this repeater'} to this PC's current time? The repeater may reject backwards adjustments.`))void runClock(entry,true)};details.append(buttons);if(clockIssue)details.append(el('p','monitor-clock-status',clockStatus));clock.append(details);card.append(clock);
   }
   const controls=el('div','monitor-actions monitor-quick-actions');for(const a of actions){const btn=el('button','secondary-button',a[0].toUpperCase()+a.slice(1));btn.type='button';btn.disabled=busy||!state.connected||!c;btn.setAttribute('aria-label',`${a} ${c?.advName||'node'} now`);btn.onclick=()=>void run(entry,a);controls.append(btn)}controls.append(remove);card.append(controls);
   const settings=el('details','monitor-schedule');settings.open=expandedSchedules.has(entry.key);const active=actions.filter(a=>entry.enabled[a]),summary=el('summary','',active.length?`Scheduled: ${active.join(', ')} · every ${entry.interval} min`:'Schedule checks');summary.addEventListener('click',()=>{if(settings.open)expandedSchedules.delete(entry.key);else expandedSchedules.add(entry.key)});settings.append(summary);
   const opts=el('div','monitor-options'),intervalLabel=el('label','', 'Interval '),interval=document.createElement('select');for(const n of [5,15,30,60,180,360])interval.add(new Option(n<60?`${n} minutes`:`${n/60} ${n===60?'hour':'hours'}`,String(n)));interval.value=String(entry.interval);interval.onchange=()=>{entry.interval=Number(interval.value);for(const a of actions)if(entry.enabled[a])entry.next[a]=Date.now()+entry.interval*60000;save();summary.textContent=actions.some(a=>entry.enabled[a])?`Scheduled: ${actions.filter(a=>entry.enabled[a]).join(', ')} · every ${entry.interval} min`:'Schedule checks'};intervalLabel.append(interval);opts.append(intervalLabel);
   for(const action of actions){const label=el('label'),checkbox=document.createElement('input');checkbox.type='checkbox';checkbox.checked=entry.enabled[action];checkbox.onchange=()=>{entry.enabled[action]=checkbox.checked;entry.next[action]=checkbox.checked?Date.now()+entry.interval*60000:0;save();summary.textContent=actions.some(a=>entry.enabled[a])?`Scheduled: ${actions.filter(a=>entry.enabled[a]).join(', ')} · every ${entry.interval} min`:'Schedule checks'};label.append(checkbox,document.createTextNode(` ${action[0].toUpperCase()+action.slice(1)}`));opts.append(label)}settings.append(opts);card.append(settings);
   return card;
 }
 $('monitor-search').addEventListener('input',render);
 $('monitor-add').onclick=async()=>{load();const key=$('monitor-select').value;if(!node||!key||!contacts().some(c=>keyOf(c)===key)){ $('monitor-status').textContent='Connect your radio and choose a node.';return}if(entries.some(e=>e.key===key))return;const chosen=contacts().find(c=>keyOf(c)===key),identity=node;let password='';if(chosen?.type===2){password=await askPassword(chosen.advName||'this repeater');if(password===null)return}if(chosen?.type===2&&password){try{await savePassword(key,password);if(node!==identity||$('monitor-select').value!==key){$('monitor-status').textContent='Password saved; select the repeater again to add it.';return}$('monitor-password').value=''}catch(e){$('monitor-status').textContent=e.message;return}}entries.push({key,interval:30,enabled:{ping:false,trace:false,telemetry:false},next:{},results:{}});if(!save()){entries.pop();return}if(globalSchedule.enabled){globalSchedule.next[key]=Date.now()+globalSchedule.interval*60000;if(!saveGlobal()){$('monitor-status').textContent='Node added, but its global telemetry schedule could not be saved.';render();return}}$('monitor-status').textContent='Node added. Choose which checks to schedule.';render()};
 async function runClock(entry,sync){load();const contact=contacts().find(c=>keyOf(c)===entry.key),identity=node,conn=getConnection();if(busy||!state.connected||contact?.type!==2)return;busy=true;entry.clock={...(entry.clock||{}),status:sync?'Sending PC time and checking the repeater…':'Reading repeater time…'};save();render();try{const value=await readRepeaterClock(contact,sync);if(node===identity&&getConnection()===conn&&entries.includes(entry)){entry.clock={value,readAt:Date.now(),status:sync?'Sync accepted; time read back from the repeater.':'Time received from the repeater.'};save()}}catch(error){if(node===identity&&entries.includes(entry)){entry.clock={...(entry.clock||{}),status:`${sync?'Sync not confirmed':'Time unavailable'}: ${error?.message||String(error)}`};save()}}finally{busy=false;render()}}
 async function ping(c,conn){if(c.type===2){const start=performance.now(),r=await exclusive(()=>conn.tracePath(new Uint8Array([c.publicKey[0]]),10000));return `Direct repeater trace replied in ${Math.round(performance.now()-start)} ms · SNR ${r.lastSnr} dB (short hash)`}if(c.type!==1)throw Error('Ping is only available for chat contacts and repeaters.');
  let expected=null,early=[],timer,finished=false,resolveAck;const ackResult=new Promise(resolve=>resolveAck=resolve);const onAck=ack=>{if(expected===null){if(early.length<20)early.push(ack);return}if(ack.ackCode===expected&&!finished){finished=true;resolveAck(ack)}};conn.on(Constants.PushCodes.SendConfirmed,onAck);const start=performance.now();try{const response=await exclusive(()=>sendFloodMessage(conn,c.publicKey,'ping',{canSend:()=>state.connected&&getConnection()===conn,onRouteWarning:message=>toast(message,'warn')}));expected=response?.expectedAckCrc;const outgoing=addMessage({key:'dm:'+keyOf(c),text:'ping',timestamp:Math.floor(Date.now()/1000),direction:'out',status:'queued',unread:false,expectedAckCrc:expected});if(!Number.isInteger(expected))return 'Ping queued; acknowledgement unavailable';for(const ack of early)onAck(ack);if(!finished)timer=setTimeout(()=>{finished=true;resolveAck(null)},Math.min(45000,Math.max(5000,(Number(response.estTimeout)||10000)+3000)));const ack=await ackResult;if(ack&&outgoing){outgoing.status='delivered';persistHistory();renderMessages()}return ack?`Delivered · ${Math.round(performance.now()-start)} ms`:'No delivery acknowledgement';}finally{if(timer)clearTimeout(timer);conn.off(Constants.PushCodes.SendConfirmed,onAck)}}
 function retryEnabled(entry, source) {
  return source === 'manual' || (source === 'global' ? globalSchedule.enabled : entry.enabled.telemetry);
 }

 function setGlobalNext(entry, time) {
  const old = globalSchedule.next[entry.key];
  globalSchedule.next[entry.key] = time;
  if (saveGlobal()) return true;
  if (old === undefined) delete globalSchedule.next[entry.key];
  else globalSchedule.next[entry.key] = old;
  return false;
 }

 function finishTelemetryRetry(entry, now) {
  delete entry.telemetryRetry;
  // Skip regular polls that fell inside the retry series.
  if (entry.enabled.telemetry && entry.next.telemetry <= now) entry.next.telemetry = now + entry.interval * 60000;
  if (globalSchedule.enabled && globalSchedule.next[entry.key] <= now)
   setGlobalNext(entry,now + globalSchedule.interval * 60000);
 }

 async function readTelemetry(contact, conn, canSend) {
  if (state.contacts.filter(node => hex(node.publicKey,6) === hex(contact.publicKey,6)).length !== 1)
   throw Error('Node key prefix is ambiguous.');
  const password = contact.type === 2 ? await getPassword(keyOf(contact)) : '';
  if (!canSend()) throw Error('Radio connection or monitoring settings changed.');
  let route = null;
  const result = await exclusive(async () => {
   try {
    return await requestFloodTelemetry(conn,contact.publicKey,Constants,{password,canSend,onRoute:value=>{route=value}});
   } catch (error) {
    throw Error(`Telemetry request failed or timed out (${error?.message || String(error)}). Check the repeater and telemetry permissions.`);
   }
  },false,120000);
  const data = decodeTelemetry(result.lppSensorData);
  const count = data.values.length ? `${data.values.length} measurement(s)` : 'No supported measurements';
  const path = route === 1 ? 'flood' : route === 0 ? 'direct route (flood not used)' : 'route not reported';
  return {data,text:`${count} · ${path}`};
 }

 async function run(entry, action, source = 'manual', retry = null) {
  load();
  const contact = contacts().find(item => keyOf(item) === entry.key), identity = node, conn = getConnection();
  if (busy || !state.connected || !contact || !entries.includes(entry)) return;
  if (retry && (entry.telemetryRetry !== retry || !retryEnabled(entry,source))) return;
  const telemetry = action === 'telemetry', now = Date.now(), previous = entry.results[action];
  const latestData = previous?.data ? {data:previous.data,dataTime:previous.dataTime || previous.time} : {};
  if (!retry) {
   if (telemetry && globalSchedule.enabled &&
       !setGlobalNext(entry,now + globalSchedule.interval * 60000) && source === 'global') return;
   if (source !== 'global' || !entry.enabled.telemetry || !entry.next.telemetry || entry.next.telemetry <= now + 15000)
    entry.next[action] = now + entry.interval * 60000;
   if (telemetry) delete entry.telemetryRetry;
  }
  busy = true;
  if (telemetry) runningTelemetry = entry;
  entry.lastContact = lastContactTime(entry,contact,now);
  entry.results[action] = {text:'Checking…',time:now,...latestData};
  save();
  render();
  const attached = () => node === identity && hex(state.self?.publicKey) === identity && entries.includes(entry);
  const canSend = () => attached() && getConnection() === conn && state.connected &&
   (!retry || retryEnabled(entry,source)) && contacts().some(item => keyOf(item) === entry.key);
  try {
   let text, data;
   if (telemetry) ({text,data} = await readTelemetry(contact,conn,canSend));
   else if (action === 'ping') text = await ping(contact,conn);
   else {
    const path = tracePathFor(contact), result = await exclusive(() => conn.tracePath(path,10000));
    const hashes = Array.from(result.pathHashes || [],value => value.toString(16).padStart(2,'0'));
    text = `Trace replied · ${hashes.length} reported hop(s) · last SNR ${result.lastSnr} dB; hashes ${hashes.join(' → ') || 'not reported'}`;
   }
   if (!attached()) return;
   const time = Date.now();
   if (telemetry && getConnection() !== conn) throw Error('Radio connection changed.');
   entry.results[action] = {text,time,...(data ? {data,dataTime:time} : {})};
   if (retry) finishTelemetryRetry(entry,time);
   if (telemetry && contact.type === 2) {
    entry.voltage = addVoltageReading(entry.voltage,data,time,true);
    entry.power = appendPowerReading(entry.power,data,time);
   }
   save();
  } catch (error) {
   if (!attached()) return;
   const time = Date.now(), retriesExhausted = retry?.attempt === maxRetries;
   entry.results[action] = {text:`Unavailable: ${error?.message || String(error || 'no response')}`,time,...latestData};
   if (telemetry && retryEnabled(entry,source)) {
    if (retriesExhausted) {
     entry.results[action].retriesExhausted = true;
     finishTelemetryRetry(entry,time);
    } else entry.telemetryRetry = {source,attempt:(retry?.attempt || 0) + 1,due:time + retryDelay};
   } else if (retry) finishTelemetryRetry(entry,time);
   save();
  } finally {
   runningTelemetry = null;
   busy = false;
   render();
  }
 }

 function scheduleChecks() {
  load();
  const now = Date.now();
  if (now >= nextStaleAt) render();
  if (!state.connected || !node || busy) return;
  const regular = now >= nextRegularCheck;
  const dueRetries = [];
  for (const entry of entries) {
   const retry = entry.telemetryRetry;
   if (!retry) continue;
   if (!retryEnabled(entry,retry.source)) {
    delete entry.telemetryRetry;
    save();
    render();
   } else if (retry.due <= now) dueRetries.push(entry);
  }
  if (!regular && !dueRetries.length) return;
  const known = new Set(contacts().map(keyOf));
  const nextRetry = dueRetries.filter(entry => known.has(entry.key))
   .sort((a,b) => a.telemetryRetry.due - b.telemetryRetry.due)[0];
  if (nextRetry) {
   const retry = nextRetry.telemetryRetry;
   void run(nextRetry,'telemetry',retry.source,retry);
   return;
  }
  if (!regular) return;
  nextRegularCheck = now + 15000;
  for (const entry of entries) {
   if (!known.has(entry.key)) continue;
   const due = actions.find(action => entry.enabled[action] && entry.next[action] && entry.next[action] <= now &&
    (action !== 'telemetry' || !entry.telemetryRetry));
   if (due) { void run(entry,due,'node'); return; }
   if (!globalSchedule.enabled || entry.telemetryRetry) continue;
   const next = globalSchedule.next[entry.key];
   if (!Number.isFinite(next)) setGlobalNext(entry,now + globalSchedule.interval * 60000);
   else if (next <= now) { void run(entry,'telemetry','global'); return; }
  }
 }
 setInterval(scheduleChecks,1000);
 function summary(){load();return entries.map(e=>({key:e.key,contact:contacts().find(c=>keyOf(c)===e.key),enabled:{...e.enabled},results:e.results}));}
 return {render,summary};
}

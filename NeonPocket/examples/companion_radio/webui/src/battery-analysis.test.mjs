import test from 'node:test';
import assert from 'node:assert/strict';
import {batteryVoltageWarning,dailyRecovery,dailyUsage,morningTrend,voltageGapLimit,voltageSummary} from './battery-analysis.js';
import {appendPowerReading,integratePower,powerChannel,powerHistory} from './battery-power.js';
import {DAY,HOUR,daylightDays,daylightIntervals,repeaterCalendar} from './repeater-daylight.js';
import {decodeTelemetry} from './telemetry.js';
import {pruneVoltageHistory,voltageTracePaths} from './voltage-history.js';

const now = Date.UTC(2026, 5, 20, 15);
const available = [[now - 7 * DAY,3.84],[now - DAY - HOUR,3.73],[now,3.69]];

test('battery warnings distinguish low, critical and stale readings', () => {
  assert.equal(batteryVoltageWarning(null,now,now),null);
  assert.equal(batteryVoltageWarning(12.4,now,now),null);
  assert.equal(batteryVoltageWarning(3.51,now,now),null);
  assert.deepEqual(batteryVoltageWarning(3.50,now,now),{critical:false,stale:false});
  assert.deepEqual(batteryVoltageWarning(3.31,now,now),{critical:false,stale:false});
  assert.deepEqual(batteryVoltageWarning(3.30,now,now),{critical:true,stale:false});
  assert.deepEqual(batteryVoltageWarning(3.18,now-DAY,now),{critical:true,stale:true});
  assert.equal(batteryVoltageWarning(3.18,now+1,now),null);
});

test('changing to 30-minute polling keeps older readings joined by dashed segments', () => {
  const points = [0, 6 * HOUR, 9 * HOUR, 9.5 * HOUR].map((time, x) => ({time, x, y: 3 - x}));
  assert.deepEqual(voltageTracePaths(points, voltageGapLimit(30)), {
    solid: 'M2 1 L3 0', gaps: 'M0 3 L1 2 M1 2 L2 1'
  });
  assert.deepEqual(voltageTracePaths(points.slice(0, 1), voltageGapLimit(30)), {solid: '', gaps: ''});
});

test('irregular weeks use real elapsed time, report gaps and suppress stale changes', () => {
  const result = voltageSummary(available,now - 7 * DAY,now,HOUR);
  assert.deepEqual(result.week,{mv:-150,elapsed:7*DAY});
  assert.deepEqual(result.day,{mv:-40,elapsed:25*HOUR});
  assert.equal(result.gaps.length,2);
  const stale = voltageSummary(available,now - 7 * DAY,now + DAY,HOUR);
  assert.equal(stale.stale,true);
  assert.deepEqual(stale.latest,[now,3.69]);
  assert.equal(stale.week,null);
  assert.equal(voltageSummary([[now - DAY - 3*HOUR,3.8],[now,3.69]],now-DAY,now,HOUR).day,null);
});

test('a 26-reading archived week reports −150 mV, preserving timestamps and deduplicating', () => {
  const input = Array.from({length:26}, (_,i) => [
    now - Math.round((25-i) * 7 * DAY / 25) - (i % 3)*3600000, 3.84 - .15*i/25
  ]);
  input[25] = [now,3.69];
  const samples = pruneVoltageHistory([...input,[now,3.69]],now,true);
  const result = voltageSummary(samples,now - 7*DAY,now,2*HOUR);
  assert.equal(result.points.length,26);
  assert.deepEqual(result.week,{mv:-150,elapsed:7*DAY});
  assert.equal(result.points[7][0],input[7][0]);
  assert.equal(Object.hasOwn(result,'solarYield'),false);
  assert.equal(Object.hasOwn(result,'percentage'),false);
});

test('morning recovery uses the pre-sunrise median, keeps signed rises, and marks missing mornings', () => {
  const day = Date.UTC(2026, 5, 19);
  const days = daylightDays(repeaterCalendar('UTC'),day,day+3*DAY,null,{start:360,end:1080});
  const data = [
    [day+4*HOUR,9], [day+5*HOUR,3.8], [day+5.5*HOUR,3.82], [day+14*HOUR,3.76],
    [day+DAY+5.25*HOUR,3.70], [day+DAY+5.75*HOUR,3.72],
    [day+2*DAY+12*HOUR,3.85]
  ];
  const rows = dailyRecovery(data,days,day+2*DAY+17*HOUR);
  assert.ok(Math.abs(rows[0].morning - 3.81) < 1e-9);
  assert.equal(rows[0].riseMv,-50);
  assert.equal(rows[0].netMv,-100);
  assert.equal(rows[0].peakCount,1);
  assert.equal(rows[1].nextMorning,null);
  assert.equal(rows[1].netMv,null);
  assert.equal(rows[2].morning,null);
  assert.equal(rows[2].pending,true);
  assert.equal(morningTrend(rows,day+DAY,false),'Falling');
  assert.equal(morningTrend(rows,day+2*DAY,false),'Insufficient data');
  assert.equal(morningTrend(rows,day+DAY,true),'Insufficient data');
  const pending = dailyRecovery([[day+5.5*HOUR,3.8]],days,day+DAY+5.1*HOUR);
  assert.equal(pending[0].morningCount,1);
  assert.equal(pending[0].pending,true);
});

test('24-hour changes follow the latest reading for each date and use elapsed time across DST', () => {
  const zone = repeaterCalendar('Europe/London');
  const first = Date.UTC(2026, 2, 28);
  const days = daylightDays(zone, first, first + 5 * DAY, null, null);
  const previous = [Date.UTC(2026, 2, 28, 16, 5), 3.91];
  const current = [Date.UTC(2026, 2, 29, 16), 3.94];
  const lower = [Date.UTC(2026, 2, 30, 16), 3.9];
  const same = [Date.UTC(2026, 2, 31, 16), 3.9];
  const samples = [[Date.UTC(2026, 2, 28, 15), 4.14], previous,
    [Date.UTC(2026, 2, 29, 8), 4.20], current, lower, same,
    [Date.UTC(2026, 3, 1, 12), 4.22], [Date.UTC(2026, 3, 1, 16), 4.25]];
  const rows = dailyRecovery(samples,days,Date.UTC(2026,3,1,13));
  assert.deepEqual(rows[1].dayChange,{mv:30,current,previous});
  assert.equal(rows[2].dayChange.mv,-40);
  assert.equal(rows[3].dayChange.mv,0);
  assert.equal(rows[4].dayChange,null);
});

test('repeater daylight and daily coverage follow local DST, independent of browser time zone', () => {
  const calendar = repeaterCalendar('Europe/London');
  const spring = Date.UTC(2026,2,29), autumn = Date.UTC(2026,9,25);
  const manual = {start:360,end:1080};
  const [march,april] = daylightDays(calendar,spring,spring+DAY,null,manual);
  assert.equal(march.end-march.start,23*HOUR);
  assert.equal(new Date(march.rise).toISOString(),'2026-03-29T05:00:00.000Z');
  assert.equal(april.start,march.end);
  const [october] = daylightDays(calendar,autumn,autumn,null,manual);
  assert.equal(october.end-october.start,25*HOUR);
  assert.equal(new Date(october.rise).toISOString(),'2026-10-25T06:00:00.000Z');
  assert.equal(new Date(calendar.instant(spring,90)).toISOString(),'2026-03-29T01:30:00.000Z');
  assert.equal(new Date(calendar.instant(autumn,90)).toISOString(),'2026-10-25T00:30:00.000Z');
  const [solar] = daylightDays(calendar,spring,spring,{lat:56,lon:-4.7},null);
  assert.equal(calendar.date(solar.rise),spring);
  assert.ok((solar.set-solar.rise)/HOUR > 12 && (solar.set-solar.rise)/HOUR < 14);
  assert.ok(daylightIntervals([solar],solar.rise-HOUR,solar.rise+HOUR).length);
  assert.deepEqual(daylightIntervals(daylightDays(calendar,spring,spring,null,null),march.start,march.end),[]);
});

test('reference assumptions produce 192 mAh, 0.71 Wh and 32 mA without a solar estimate', () => {
  const usage = dailyUsage({capacity:10000,nominalV:3.7,currentMa:8,panelW:7,sunHours:6});
  assert.equal(usage.mah,192);
  assert.equal(usage.wh.toFixed(2),'0.71');
  assert.equal(usage.breakEven,32);
  assert.deepEqual(dailyUsage({panelW:7}),{mah:null,wh:null,breakEven:null});
});

test('wire decoding retains signed current and channel provenance, with no records for voltage-only devices', () => {
  const base = decodeTelemetry([1,116,1,113]);
  assert.deepEqual(appendPowerReading([],base,now),[]);
  const data = decodeTelemetry([1,116,1,113,4,116,1,144,4,117,255,156,5,117,0,50,5,128,0,2]);
  const history = appendPowerReading([],data,now);
  assert.deepEqual(powerChannel(history,4),[{time:now,volts:4,current:-100,power:-.4}]);
  assert.deepEqual(powerChannel(history,4,true),[{time:now,volts:4,current:100,power:.4}]);
  assert.deepEqual(powerChannel(history,5),[{time:now,volts:null,current:50,power:2}]);
  assert.deepEqual(powerChannel(history,6),[{time:now,volts:null,current:null,power:null}]);
  const duplicate = [now,[4,4,.15,null]];
  assert.deepEqual(powerHistory([...history,duplicate],now),[duplicate]);
  const missing = appendPowerReading(history,base,now+HOUR);
  assert.equal(powerChannel(missing,4).at(-1).current,null);
});

test('daily energy integrates actual covered time and splits signed battery current at zero', () => {
  const samples = [{time:0,current:100},{time:HOUR,current:-100},{time:5*HOUR,current:-200},
    {time:6*HOUR,current:null},{time:7*HOUR,current:-200}];
  assert.deepEqual(integratePower(samples,'current',0,DAY,2*HOUR),
    {positive:25,negative:25,net:0,coverage:HOUR,partial:true});
  assert.deepEqual(integratePower(samples,'current',HOUR/2,HOUR,HOUR),
    {positive:0,negative:25,net:-25,coverage:HOUR/2,partial:false});
  assert.equal(integratePower(samples.slice(1),'current',0,DAY,2*HOUR),null);
  const watts = [{time:0,power:2},{time:HOUR*1.5,power:4}];
  assert.deepEqual(integratePower(watts,'power',0,DAY,2*HOUR),
    {positive:4.5,negative:0,net:4.5,coverage:1.5*HOUR,partial:true});
});

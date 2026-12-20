import test from 'node:test';
import assert from 'node:assert/strict';
import {decodeTelemetry} from './src/telemetry.js';
import {WEEK_MS,deviceVoltage,addVoltageReading,pruneVoltageHistory,voltageGraphGeometry,voltageRangeStart} from './src/voltage-history.js';
const now=1800000000000, reading=decodeTelemetry([1,116,1,151]);
test('only genuine device voltage is stored',()=>{assert.equal(deviceVoltage(reading),4.07);assert.equal(deviceVoltage(decodeTelemetry([2,116,1,151])),null);assert.equal(deviceVoltage({values:{}}),null);assert.deepEqual(addVoltageReading([],reading,now),[[now,4.07]]);assert.deepEqual(addVoltageReading([[now,4.07]],{values:[]},now),[[now,4.07]])});
test('history is bounded and chronological',()=>{const rows=[[now-601000,4],[now-600001,4.1],[now,4.2],[now-WEEK_MS-1,3],[now+1,4]];const history=pruneVoltageHistory(rows,now);assert.equal(history.at(-1)[1],4.2);assert.ok(history.every(([time])=>time>=now-WEEK_MS&&time<=now));assert.ok(history.every((v,i)=>!i||v[0]>history[i-1][0]));const dense=Array.from({length:11000},(_,i)=>[now-i*60000,4]);assert.ok(pruneVoltageHistory(dense,now).length<=1009)});
test('archive keeps six calendar months and the graph filters every offered period', () => {
 const day = 24 * 60 * 60 * 1000;
 const date = new Date(2026, 7, 31, 12).getTime();
 assert.equal(voltageRangeStart('months', date), new Date(2026, 1, 28, 12).getTime());
 const oldest = voltageRangeStart('months', date);
 const rows = [oldest - 1, oldest, date - 60 * day, date - 20 * day, date - 6 * day,
  date - 2 * day, date - day / 2, date].map(time => [time, 12.5]);
 const stored = addVoltageReading(rows, {values: []}, date, true);
 assert.deepEqual(stored, rows.slice(1));
 for (const [range, count] of [['months', 7], ['30', 5], ['7', 4], ['3', 3], ['1', 2]]) {
  const graph = voltageGraphGeometry(stored, date, 3600000, voltageRangeStart(range, date));
  assert.equal(graph.points.length, count);
  assert.equal(graph.points.at(-1).x, 292);
 }
 assert.equal(voltageGraphGeometry(stored, date, 3600000, oldest).segments.length, 0);
 const dense = Array.from({length: 26000}, (_, index) => [date - index * 600000, 12.5]);
 assert.ok(pruneVoltageHistory(dense, date, true).length < 1280);
});
test('chart leaves gaps and has finite scaling for a single voltage',()=>{const g=voltageGraphGeometry([[now-7200000,4],[now-600000,4],[now,4]],now,3600000);assert.equal(g.points.length,3);assert.equal(g.segments.length,1);assert.ok(g.min<4&&g.max>4);assert.ok(g.points.every(p=>Number.isFinite(p.x)&&Number.isFinite(p.y)))});

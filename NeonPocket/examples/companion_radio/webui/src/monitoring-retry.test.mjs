import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import test from 'node:test';
import vm from 'node:vm';

const source = readFileSync(new URL('./monitoring.js',import.meta.url),'utf8');
const slice = (start,end) => source.slice(source.indexOf(start),source.indexOf(end));
const scheduler = slice(' function loadTelemetryRetry(', ' function loadPower(') +
  slice(' function retryEnabled(', ' function summary(');
const epoch = 1_800_000_000_000;
const minute = 60000;
const wait = () => new Promise(resolve => setImmediate(resolve));

function fixture({global = false,succeedAt = Infinity} = {}) {
  let timer, time = epoch;
  const sent = [], saved = [], oldReading = {values:[]};
  const contact = {type:2,publicKey:'a'.repeat(64)};
  const entry = {key:contact.publicKey, interval:5, enabled:{ping:false,trace:false,telemetry:!global},
    next:{telemetry:epoch}, results:{telemetry:{data:oldReading,dataTime:epoch-minute}}};
  const conn = {};
  const context = vm.createContext({
    actions:['ping','trace','telemetry'],state:{connected:true,self:{publicKey:'b'.repeat(64)},contacts:[contact]},
    node:'b'.repeat(64),runningTelemetry:null,nextRegularCheck:0,nextStaleAt:Infinity,busy:false,entries:[entry],
    globalSchedule:{enabled:global,interval:5,next:{[entry.key]:epoch}},
    retryDelay:3*minute,maxRetries:3,
    contacts:()=>[contact],keyOf:contact=>contact.publicKey,hex:(key,length)=>length ? key.slice(0,length*2) : key,
    getConnection:()=>conn,load(){},getPassword:async()=>'',lastContactTime:()=>0,render(){},
    save(){saved.push(JSON.stringify(entry));return true},saveGlobal:()=>true,
    requestFloodTelemetry:async (_connection,_key,_constants,{canSend})=>{
      assert.ok(canSend());
      sent.push(time);
      if (sent.length < succeedAt) throw Error('timeout');
      return {lppSensorData:{values:[1]}};
    },
    Constants:{},exclusive:work=>work(),decodeTelemetry:data=>data,addVoltageReading:()=>[],appendPowerReading:()=>[],
    Date:{now:()=>time},setInterval:callback=>{timer = callback}
  });
  vm.runInContext(scheduler,context);
  return {entry,oldReading,sent,saved,context,async tick(at){time=epoch+at;timer();await wait()}};
}

test('runs exactly three attempts after a failed scheduled poll and resumes the normal cadence', async () => {
  const {entry,tick,sent,oldReading,context} = fixture({global:true});
  await tick(0);
  assert.equal(entry.telemetryRetry.due,epoch+3*minute);
  assert.equal(entry.results.telemetry.data,oldReading);
  await tick(3*minute-1);
  assert.deepEqual(sent,[epoch]);
  await tick(3*minute);
  await tick(5*minute);
  assert.deepEqual(sent,[epoch,epoch+3*minute]);
  await tick(6*minute);
  await tick(9*minute);
  await tick(9*minute+15000);
  assert.deepEqual(sent,[epoch,epoch+3*minute,epoch+6*minute,epoch+9*minute]);
  assert.equal(entry.telemetryRetry,undefined);
  assert.equal(entry.results.telemetry.retriesExhausted,true);
  assert.equal(entry.results.telemetry.data,oldReading);
  assert.equal(context.globalSchedule.next[entry.key],epoch+14*minute);
});

test('keeps the retry across offline ticks, reloads it from storage and stops on success', async () => {
  const {entry,tick,sent,saved,context} = fixture({succeedAt:2});
  await tick(0);
  const persisted = JSON.parse(saved.at(-1));
  entry.telemetryRetry = context.loadTelemetryRetry(persisted.telemetryRetry);
  context.state.connected = false;
  await tick(3*minute);
  assert.equal(sent.length,1);
  context.state.connected = true;
  await tick(4*minute);
  await tick(4*minute+15000);
  assert.deepEqual(sent,[epoch,epoch+4*minute]);
  assert.equal(entry.telemetryRetry,undefined);
  assert.equal(entry.results.telemetry.dataTime,epoch+4*minute);
  assert.equal(context.loadTelemetryRetry({...persisted.telemetryRetry,attempt:4}),null);
});

test('removing a monitoring entry or disabling its source schedule cancels pending retries', async () => {
  const a = fixture({global:true}), b = fixture();
  await a.tick(0);
  await b.tick(0);
  a.context.globalSchedule.enabled = false;
  b.context.entries = [];
  await a.tick(3*minute);
  await b.tick(3*minute);
  assert.equal(a.entry.telemetryRetry,undefined);
  assert.equal(a.sent.length,1);
  assert.equal(b.sent.length,1);
});

test('manual telemetry retries with both periodic schedules off', async () => {
  const {entry,tick,sent,context} = fixture({succeedAt:2});
  entry.enabled.telemetry = false;
  await context.run(entry,'telemetry');
  assert.equal(entry.telemetryRetry.source,'manual');
  await tick(3*minute);
  assert.deepEqual(sent,[epoch,epoch+3*minute]);
  assert.equal(entry.telemetryRetry,undefined);
});

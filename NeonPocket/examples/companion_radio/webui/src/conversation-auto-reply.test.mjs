import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import test from 'node:test';
import vm from 'node:vm';
import {automaticReplyText,createAutoReplyRules,renderAutoReply,validateAutoReply} from './conversation-auto-reply.js';
import {channelMessageParts} from './channel-contact.js';

const rule = {enabled:true,keyword:'radio check',custom:'Heard you',fields:['hops','signal']};
const encoder = new TextEncoder();

test('matches complete words or phrases and formats requested receive data', () => {
  assert.equal(automaticReplyText(rule,{pathLen:66,snr:-7.25},'RADIO  CHECK?'),'[Auto] Heard you · 2 hops · SNR -7.3 dB');
  assert.equal(automaticReplyText(rule,{pathLen:0},'a radio check'), '[Auto] Heard you · 0 hops · SNR unavailable');
  for (const body of ['radio checker','myradio check','[Auto] radio check']) assert.equal(automaticReplyText(rule,{},body),'');
  assert.equal(automaticReplyText({...rule,keyword:'test [1]',fields:[]},{},'Test [1]!'),'[Auto] Heard you');
  assert.equal(automaticReplyText({...rule,fields:['signal'],custom:''},{snr:0},'radio check'),'[Auto] SNR 0 dB');
  const max = validateAutoReply({...rule,custom:'é'.repeat(46)});
  assert.ok(encoder.encode(automaticReplyText(max,{},'radio check')).length <= 140);
  assert.throws(() => validateAutoReply({...rule,template:'é'.repeat(71)}),/140 UTF-8 bytes/);
  assert.throws(() => validateAutoReply({...rule,keyword:''}),/Enter a keyword/);
});

test('sends the full template verbatim with fields in any order and preserves old replies', () => {
  const config = validateAutoReply({...rule,template:'RX in Helensburgh · SNR {snr} dB · {hops} hops'});
  assert.equal(automaticReplyText(config,{pathLen:0,snr:13.8},'radio check'),'RX in Helensburgh · SNR 13.8 dB · 0 hops');
  assert.equal(automaticReplyText({...config,template:'[Station] RX clear'},{},'radio check'),'[Station] RX clear');
  assert.equal(renderAutoReply(config.template,{}),'RX in Helensburgh · SNR unknown dB · unknown hops');
  assert.equal(validateAutoReply(rule).template,'[Auto] Heard you · {hop_count} · {signal}');
  assert.equal(automaticReplyText(validateAutoReply(rule),{pathLen:1,snr:3},'radio check'),'[Auto] Heard you · 1 hop · SNR 3 dB');
  assert.throws(() => validateAutoReply({...config,template:'a'.repeat(134)+'{hops}'}),/140 UTF-8 bytes/);
});

test('fills callsign using safe sender text and reserves space for a maximum-length name', () => {
  const template = '@{callsign}, heard you ({snr} dB)';
  assert.equal(renderAutoReply(template,{senderName:'MM0ABC',snr:13.8}),'@MM0ABC, heard you (13.8 dB)');
  assert.equal(renderAutoReply(template,{snr:13.8}),'@unknown station, heard you (13.8 dB)');
  assert.equal(renderAutoReply('{callsign}',{senderName:'A\n{snr}'}),'A {snr}');
  assert.equal(renderAutoReply('{callsign}',{senderName:'é'.repeat(20)}),'é'.repeat(15));
  assert.throws(() => validateAutoReply({...rule,template:'x'.repeat(110)+'{callsign}'}),/140 UTF-8 bytes/);
});

test('rules are opt-in per conversation and radio, with freshness and pacing checks', () => {
  const values = new Map();
  const storage = {getItem:key=>values.get(key),setItem:(key,value)=>values.set(key,value)};
  let time = 1_800_000_000_000, owner = 'first';
  const create = () => createAutoReplyRules({storage,getOwner:()=>owner,now:()=>time});
  const item = (timestamp = time / 1000) => ({direction:'in',timestamp,pathLen:1,snr:4});
  const rules = create();
  assert.equal(rules.match('channel',item(),'radio check'),null);
  rules.save('channel',rule);
  rules.save('direct',rule);
  assert.equal(create().get('channel').enabled,true);
  assert.equal(rules.match('channel',item(time/1000-5),'radio check'),null);
  const pending = rules.match('channel',item(),'radio check');
  assert.ok(pending.isCurrent());
  assert.equal(rules.match('direct',item(),'radio check'),null);
  time += 11000;
  assert.equal(rules.match('channel',item(),'radio check'),null);
  assert.ok(rules.match('direct',item(),'radio check'));
  rules.save('channel',{...rule,enabled:false});
  assert.equal(pending.isCurrent(),false);
  owner = 'second';
  assert.equal(rules.get('direct'),null);
});

test('live channel, direct and room replies use the existing send paths and skip own room posts', async () => {
  const app = readFileSync(new URL('./app.js',import.meta.url),'utf8');
  const code = app.slice(app.indexOf('function roomAuthorName('),app.indexOf('function messageSource(')) +
    app.slice(app.indexOf('async function queueConversationMessage('),app.indexOf('const autoReplyDialog'));
  const own = 'ac'.repeat(32);
  const channel = {channelIdx:3,name:'#scotland',secret:[1],replyFingerprint:'abc'};
  const direct = {key:'dm:friend',name:'Friend',contact:{type:1,publicKey:'contact',advName:'MM0DIR'}};
  const room = {key:'room:server',name:'Room',room:{},contact:{type:3,publicKey:'server'}};
  const group = {key:'ch:3',name:channel.name,channel};
  const targets = new Map([group,direct,room].map(info=>[info.key,info]));
  const sent = [], history = [];
  const values = new Map(), storage = {getItem:key=>values.get(key),setItem:(key,value)=>values.set(key,value)};
  let now = Date.now();
  const autoReplyRules = createAutoReplyRules({storage,getOwner:()=>own,now:()=>now});
  const context = vm.createContext({
    autoReplyRules,autoReplyPending:false,incomingNotificationsReady:true,radioBackupActive:false,
    state:{connected:true,self:{publicKey:own,name:'My Radio'},contacts:[{publicKey:'00112233'.padEnd(64,'0'),advName:'MM0RM'}]},
    targetInfo:key=>targets.get(key),roomTools:{targets:()=>[room]},hex:key=>key,channelMessageParts,
    channelScope:()=> 'default', encoder, exclusive:fn=>fn(), recentAcks:[],
    connection:{getChannel:async()=>channel,sendChannelTextMessage:async(...args)=>sent.push(args)},
    sendFloodMessage:async (_radio,key,text)=>{sent.push([key,text]);return {result:1}},
    addMessage:message=>{history.push(message);return message}, persistHistory(){},renderMessages(){},toast(){}
  });
  vm.runInContext(code,context);
  for (const info of targets.values()) {
    autoReplyRules.save(context.autoReplyIdentity(info),{...rule,template:'{callsign}, heard you · {hop_count} · {signal}'});
  }
  const say = async (key,text,authorPrefix) => {
    context.considerAutoReply({key,text,authorPrefix,direction:'in',timestamp:Math.floor(now/1000),pathLen:2,snr:-9});
    await new Promise(resolve=>setImmediate(resolve));
  };
  await say(group.key,'My Radio: radio check');
  await say(group.key,'Radio check: irrelevant message');
  await say(room.key,'radio check',own.slice(0,8));
  assert.equal(sent.length,0);
  await say(group.key,'Other: radio check');
  now += 11000;
  await say(direct.key,'radio check');
  now += 11000;
  await say(room.key,'radio check','00112233');
  const reply = ', heard you · 2 hops · SNR -9 dB';
  assert.deepEqual(sent,[[3,'Other'+reply],['contact','MM0DIR'+reply],['server','MM0RM'+reply]]);
  assert.deepEqual(history.map(row=>[row.key,row.status]),[[group.key,'queued'],[direct.key,'queued'],[room.key,'queued']]);
  now += 61000;
  await say(room.key,'radio check','deadbeef');
  assert.deepEqual(sent.at(-1),['server','unknown station'+reply]);
});

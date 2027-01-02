import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import vm from 'node:vm';

// Run the application's real message ingestion with synthetic radio messages.
const source = readFileSync(new URL('./app.js', import.meta.url), 'utf8');
function section(start, end) { const a=source.indexOf(start), b=source.indexOf(end,a); assert.ok(a>=0 && b>a); return source.slice(a,b); }
test('muted channels and contacts retain messages without alerts, including before identity sync', async () => {
  const saved = new Map([['radio:muted-channels', JSON.stringify(['1:Public'])]]);
  const alerts=[], board=[], keywords=[], radioQueue=[], toasts=[];
  let haveIdentity = false, queueReads = 0;
  const contact={type:1, publicKey:new Uint8Array([10,11]), advName:'Friend'};
  const context={state:{channels:[{channelIdx:1,name:'Public'},{channelIdx:2,name:'Other'}], contacts:[contact],messages:[],view:'home',selected:''},
    localStorage:{getItem:k=>saved.get(k)??null,setItem:(k,v)=>saved.set(k,v)}, historyKey:()=>haveIdentity ? 'radio' : '',
    channelSender(message){return /^([^:]+): /.exec(message.text)?.[1]||''},
    targetInfo:key=>key==='dm:0a0b'?{name:'Friend'}:key==='ch:2'?{name:'#Other'}:null,
    channelKey:c=>`ch:${c.channelIdx}`,hex:a=>Array.from(a,b=>b.toString(16).padStart(2,'0')).join(''),
    renderMessages(){},renderHome(){},persistHistory(){},contactHopMap:{schedule(){}},considerAutoReply(){},
    channelPathCapture:{match:async message=>message.text==='Rover: muted again'?['ab']:undefined},toast(text){toasts.push(text)},
    keywordWatch:{check:(m,options)=>keywords.push(options.muted)},
    window:{__MCC_NOTIFY_BOARD_MESSAGE:label=>board.push(label)},document:{hidden:true},
    fetch:(url,request)=>{alerts.push({url,...JSON.parse(request.body)});return Promise.resolve()}, MAX_HISTORY_MESSAGES:100,
    txActivity:{received(){}},secureComs:{ingest:()=>false},repeaterTools:{handleMessage:()=>false},commandDiscovery:{ingest:()=>false},roomTools:{noteMessage(){}},
    messageId:(...parts)=>parts.join(':'),Date,Math,Set,JSON,
    incomingNotificationsReady:false,pendingIncomingMessages:[],
    connection:{syncNextMessage:async()=>{queueReads++; return radioQueue.shift();}}};
  vm.createContext(context);
  vm.runInContext(section('function matchesMutedChannel(', 'function initials(')+section('function recoverDetectorConversation(', 'function normalizeTargets(')+section('function roomAuthor(', 'function refreshNearbyFromContacts(')+section('async function syncMessages(', 'async function refreshStats('), context);
  const channel=(idx,text)=>({channelMessage:{channelIdx:idx,text,senderTimestamp:1}});
  const direct=text=>({contactMessage:{pubKeyPrefix:new Uint8Array([10,11]),text,senderTimestamp:2}});
  radioQueue.push(channel(1,'muted'));
  await context.syncMessages();
  assert.equal(queueReads,0); assert.equal(alerts.length,0);
  haveIdentity = true;
  context.incomingNotificationsReady = true;
  await context.syncMessages();
  assert.equal(context.state.messages.length,1); assert.equal(alerts.length,0); assert.equal(board.length,0); assert.equal(keywords[0],true);
  context.state.channels=[]; // A failed channel refresh must still honour the saved slot.
  context.ingestWaiting(channel(1,'offline slot')); assert.equal(alerts.length,0);
  context.state.channels=[{channelIdx:1,name:'Public'},{channelIdx:2,name:'Other'}];
  context.toggleChannelMute('dm:0a0b');
  context.ingestWaiting(direct('muted direct')); assert.equal(alerts.length,0); assert.equal(context.state.messages.length,3);
  context.toggleChannelMute('dm:0a0b');
  context.ingestWaiting(direct('unmuted direct')); context.ingestWaiting(channel(2,'Rover: unmuted channel'));
  assert.deepEqual(alerts, [
    {url:'/api/notify',title:'MeshCore · Direct message',body:'From Friend'},
    {url:'/api/notify',title:'MeshCore · Channel message',body:'From Rover · #Other'},
  ]);
  assert.deepEqual(board,['From Friend','From Rover · #Other']);
  assert.ok(toasts.includes('Channel message · From Rover · #Other'));
  assert.equal(alerts.length,2); assert.equal(board.length,2); assert.equal(context.state.messages.length,5);
  context.connection.syncNextMessage = async () => {
    context.incomingNotificationsReady = false;
    return channel(1,'received during reconnect');
  };
  await context.syncMessages();
  assert.equal(context.pendingIncomingMessages.length,1);
  assert.equal(alerts.length,2);
  context.incomingNotificationsReady = true;
  context.ingestWaiting(context.pendingIncomingMessages.shift());
  assert.equal(context.state.messages.length,6);
  assert.equal(alerts.length,2);

  // Existing mutes must still work if the radio's channel name changes.
  context.state.channels[0].name = '#Renamed';
  context.ingestWaiting(channel(1,'Rover: muted after rename'));
  assert.equal(context.state.messages.length,7);
  assert.equal(keywords.at(-1),true);
  assert.equal(alerts.length,2);
  assert.equal(board.length,2);
  assert.ok(!toasts.some(text=>text.includes('Renamed')));
  assert.equal(context.channelIsMuted('ch:10'),false);

  context.toggleChannelMute('ch:1');
  assert.deepEqual(JSON.parse(saved.get('radio:muted-channels')),[]);
  context.ingestWaiting(channel(1,'Rover: explicitly unmuted'));
  assert.equal(alerts.length,3);
  assert.equal(board.length,3);

  context.toggleChannelMute('ch:1');
  assert.deepEqual(JSON.parse(saved.get('radio:muted-channels')),['1']);
  context.ingestWaiting(channel(1,'Rover: muted again'));
  await Promise.resolve();
  assert.equal(context.state.messages.at(-1).heardChannel,'#Renamed');
  assert.deepEqual(context.state.messages.at(-1).repeaterPath,['ab']);
  assert.equal(alerts.length,3);
  assert.equal(board.length,3);

  const formerRoom = {type:3, publicKey:new Uint8Array([12,13]), advName:'Former room'};
  context.state.contacts.push(formerRoom);
  const alertText = 'BLE detected | 2026-12-31 17:15:57 UTC | 00:11:22:33:44:55 public -51 dBm';
  const received = {pubKeyPrefix:formerRoom.publicKey, text:alertText, senderTimestamp:3, pathLen:255};
  context.ingestWaiting({contactMessage:received});
  assert.equal(context.state.messages.at(-1).key,'dm:0c0d');
  assert.equal(alerts.at(-1).title,'MeshCore · Direct message');

  context.ingestWaiting({contactMessage:{...received, text:'A room post',authorPrefix:new Uint8Array([1,2,3,4])}});
  const roomPost=context.state.messages.at(-1);
  assert.equal(roomPost.key,'room:0c0d');
  context.recoverDetectorConversation(roomPost);
  assert.equal(roomPost.key,'room:0c0d');

  const oldAlert={key:'room:0c0d',direction:'in',text:alertText,unread:true};
  context.recoverDetectorConversation(oldAlert);
  assert.equal(oldAlert.key,'dm:0c0d');
  assert.equal(oldAlert.unread,true);
});

import fs from 'node:fs';
import vm from 'node:vm';
import assert from 'node:assert/strict';
const source=fs.readFileSync(new URL('./app.js',import.meta.url),'utf8');
const start=source.indexOf('function historyKey()');
const end=source.indexOf('function channelKey(',start);
assert(start>=0&&end>start);
function harness(initial={}, failWrites=false){
 const data=new Map(Object.entries(initial));let failed=failWrites,notice='',toasts=0;
 const localStorage={getItem:k=>data.get(k)??null,setItem:(k,v)=>{if(failed)throw Error('quota');data.set(k,v)},removeItem:k=>data.delete(k)};
 const context={state:{self:{publicKey:'node'},messages:[],historyNode:''},connection:{sessionId:'session'},localStorage,MAX_HISTORY_MESSAGES:5000,MAX_MESSAGE_BYTES:140,hex:v=>v,hashText:v=>v,toast:()=>toasts++,document:{getElementById:()=>({set textContent(v){notice=v},classList:{toggle(){}}})}};
 vm.createContext(context);vm.runInContext(source.slice(start,end)+'\nthis.test={persistHistory,readHistory,loadHistoryForNode};',context);
 return {context,data,get notice(){return notice},get toasts(){return toasts},fail(v){failed=v}};
}
const message={id:'1',key:'ch:0',text:'hello',timestamp:42,direction:'in'};
{
 const h=harness();h.context.state.messages=[message];assert.equal(h.context.test.persistHistory(),true);assert.equal(JSON.parse(h.data.get('rcc6-history-node'))[0].text,'hello');assert.match(h.notice,/saved on this device/);
}
{
 const key='rcc6-history-node',bad='{broken';const h=harness({[key]:bad});h.context.test.loadHistoryForNode();assert.equal(h.data.get(key),bad);assert.match(h.notice,/could not be read/);assert.equal(h.context.test.persistHistory(),false);assert.equal(h.data.get(key),bad);
}
{
 const pending='rcc6-history-pending-session';const h=harness({[pending]:JSON.stringify([message])},true);h.context.test.loadHistoryForNode();assert(h.data.has(pending));assert.match(h.notice,/could not save/i);assert.equal(h.toasts,1);h.context.test.persistHistory();assert.equal(h.toasts,1);
}
{
 const pending='rcc6-history-pending-session';const h=harness({[pending]:'{broken'});h.context.test.loadHistoryForNode();assert.equal(h.data.get(pending),'{broken');assert.match(h.notice,/pending message history/i);h.context.test.persistHistory();assert.match(h.notice,/pending message history/i);
}
{
 const h=harness();h.context.state.messages=Array.from({length:5002},(_,i)=>({...message,id:String(i)}));h.context.test.persistHistory();const saved=JSON.parse(h.data.get('rcc6-history-node'));assert.equal(saved.length,5000);assert.equal(saved[0].id,'2');
}

{
 const h = harness();
 const {context} = h;
 Object.assign(context, {
  closeMessageMenu() {}, showChannelScope() {}, renderMessages() {}, renderHome() {}, jumpToUnread() {},
  channelIsMuted: key => key === 'ch:0',
  $: () => ({}),
  messageTab: 'direct'
 });
 const filterStart = source.indexOf('function messageTabFor(');
 const filterEnd = source.indexOf('function historyConversation(', filterStart);
 const markStart = source.indexOf('function markMessagesRead(');
 const markEnd = source.indexOf('function renderRadio(', markStart);
 assert(filterStart >= 0 && filterEnd > filterStart && markStart >= 0 && markEnd > markStart);
 vm.runInContext(source.slice(filterStart, filterEnd) + source.slice(markStart, markEnd), context);
 context.state.view = 'messages';
 context.state.messages = [
  {...message, id: 'first', key: 'ch:1', unread: true},
  {...message, id: 'second', key: 'ch:1', unread: true},
  {...message, id: 'muted', unread: true},
  {...message, id: 'orphan', key: 'ch:9', unread: true}
 ];
 context.selectTarget('ch:1');
 assert.equal(context.unreadCountsByConversation().get('ch:1'), 2, 'opening leaves both unread');
 context.markMessagesRead('ch:1', 'first');
 assert.equal(context.unreadCountsByConversation().get('ch:1'), 1);
 const saved = JSON.parse(h.data.get('rcc6-history-node'));
 assert.equal(saved.find(item => item.id === 'first').unread, false);
 assert.equal(saved.find(item => item.id === 'second').unread, true);
 h.fail(true);
 context.markMessagesRead('ch:1');
 assert.equal(context.unreadCountsByConversation().get('ch:1'), 1, 'failed write keeps the unread flag');
 h.fail(false);
 context.markMessagesRead('ch:1');
 assert.equal(context.unreadCountsByConversation().has('ch:1'), false);
 const remaining = context.unreadCountsByConversation();
 assert.equal(remaining.size, 1);
 assert.equal(remaining.get('ch:9'), 1, 'only the other unmuted conversation remains unread');
 assert.equal(context.state.messages.find(item => item.id === 'muted').unread, true);
}
console.log('Local message history: persistence, 5,000 limit, corrupt data protection and failed-save recovery passed.');

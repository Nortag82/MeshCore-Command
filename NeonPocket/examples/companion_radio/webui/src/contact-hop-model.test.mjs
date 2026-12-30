import assert from 'node:assert/strict';
import test from 'node:test';
import {advertisedPosition, contactHopAnchor, contactHopRoute, groupHopSources, heardChannelRoutes, hopIndex, locatedRouteSegments} from './contact-hop-model.js';
import {channelSender} from './channel-contact.js';
import {storedChannelPath} from './packet-path.js';

const hex = bytes => Buffer.from(bytes ?? []).toString('hex');
const repeater = prefix => ({publicKey:Buffer.from(prefix.padEnd(64,'0'),'hex'),type:2});

test('reads saved hops in transmit order with each supported ID width', () => {
  const first = repeater('abc123'), last = repeater('def456');
  const index = hopIndex([first,last],hex);
  for (const width of [1,2,3]) {
    const outPath = Buffer.concat([first.publicKey.subarray(0,width),last.publicKey.subarray(0,width)]);
    const outPathLen = new Int8Array([((width - 1) << 6) | 2])[0];
    const route = contactHopRoute({outPathLen,outPath},index,hex);
    assert.deepEqual(route.map(hop => hop.repeater),[first,last]);
    assert.equal(contactHopAnchor(route,{}),last);
  }
});

test('an ambiguous or unknown final hop leaves the coverage source unknown', () => {
  const first = repeater('ab'), last = repeater('cd12');
  const index = hopIndex([first,last,{...repeater('cd34'),type:1}],hex);
  for (const [byte,issue] of [[0xcd,'ambiguous ID'],[0xef,'unknown repeater']]) {
    const route = contactHopRoute({outPathLen:2,outPath:Buffer.from([0xab,byte])},index,hex);
    assert.equal(route[0].repeater,first);
    assert.equal(route[1].issue,issue);
    assert.equal(contactHopAnchor(route,{}),null);
  }
  assert.equal(contactHopRoute({outPathLen:65,outPath:Buffer.from([0xcd,0x12])},index,hex)[0].repeater,last);
});

test('distinguishes unknown, malformed and direct paths and preserves coordinate gaps', () => {
  const own = {advLat:56000000,advLon:-4000000};
  const route = (outPathLen,outPath) => contactHopRoute({outPathLen,outPath},new Map(),hex);
  for (const length of [-1,255,193,2,100]) assert.equal(route(length,Buffer.alloc(1)),null);
  assert.equal(contactHopAnchor(route(0),own),own);
  assert.equal(contactHopAnchor(route(255),own),null);
  const local = advertisedPosition(own), middle = [55,-4], target = [55,-5];
  assert.deepEqual(local,[56,-4]);
  assert.deepEqual(advertisedPosition({advLat:20,advLon:-74}),[.00002,-.000074]);
  assert.equal(advertisedPosition({advLat:0,advLon:0}),null);
  assert.deepEqual(locatedRouteSegments([local,null,middle,target]),[[middle,target]]);
});

test('uses the first repeater for incoming channel observations, without merging a name with a contact', () => {
  const first = repeater('ab'), last = repeater('cd'), local = {};
  const index = hopIndex([first,last],hex);
  const message = {key:'ch:2',text:'Alice: Hi',direction:'in',pathLen:2,repeaterPath:['ab','cd'],heardChannel:'#local'};
  const rows = heardChannelRoutes([
    message, {...message,key:'ch:3',heardChannel:'#other'}, {...message,pathLen:0,repeaterPath:undefined},
    {...message,direction:'out'}, {...message,text:'Missing: Hi',repeaterPath:undefined}
  ],index,channelSender,storedChannelPath,key => key);
  assert.equal(rows.length,3);
  assert.deepEqual(rows.map(row => row.channel),['#local','#other','#local']);
  assert.deepEqual(rows.at(-1).route.map(hop => hop.repeater),[last,first]);
  const saved = {key:'contact',route:contactHopRoute({outPathLen:1,outPath:[0xab]},index,hex)};
  const sources = groupHopSources([...rows,saved],local,node=>({id:node === local ? 'local' : hex(node.publicKey)}));
  assert.deepEqual(sources.map(group=>group.entries.length),[1,3]);
  assert.equal(sources[1].anchor,first);
});

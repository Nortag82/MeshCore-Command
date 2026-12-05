import assert from 'node:assert/strict';
import test from 'node:test';
import {
  channelShareDetails, describeChannel, hashtagChannelSecret, parseChannelInvite, parseChannelSecret, publicChannelSecret,
} from './channel-details.js';

const privateKey = parseChannelSecret('0123456789abcdef0123456789abcdef');

test('channel labels follow the actual key', async () => {
  assert.equal((await describeChannel({name: 'Public', secret: publicChannelSecret()})).type, 'public');
  assert.equal((await describeChannel({name: 'Public', secret: privateKey})).type, 'private');
  const name = '#Scotland';
  assert.equal((await describeChannel({name, secret: await hashtagChannelSecret(name)})).type, 'hashtag');
  assert.equal((await describeChannel({name, secret: privateKey})).type, 'private');
  assert.equal((await describeChannel({name, secret: await hashtagChannelSecret(name.toLowerCase())})).type, 'private');
  assert.equal((await describeChannel({name: 'Missing', secret: new Uint8Array(16)})).type, 'channel');
});

test('invites round-trip the exact channel name and configured key', async () => {
  for (const channel of [
    {name: 'Public', secret: publicChannelSecret()},
    {name: 'Shack talk & friends', secret: privateKey},
    {name: '#radio', secret: await hashtagChannelSecret('#radio')},
    {name: '#custom key', secret: privateKey},
  ]) {
    const {invite, details} = channelShareDetails(channel);
    assert.match(invite, /^meshcore:\/\/channel\/add\?/);
    assert.deepEqual(parseChannelInvite(invite), channel);
    assert.ok(details.startsWith(`Channel name: ${channel.name}\nShared key (hex): `));
  }
  assert.throws(() => channelShareDetails({name: 'Missing', secret: new Uint8Array(16)}));
  assert.throws(() => parseChannelInvite('meshcore://channel/add?name=a&name=b&secret=' + 'ab'.repeat(16)));
});

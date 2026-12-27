import test from 'node:test';
import assert from 'node:assert/strict';
import { randomBytes, randomUUID, createHash } from 'node:crypto';
import { openRegistry } from '../../../src/Tbox.SshServer/devices/registry.mjs';
import { openControl } from '../../../src/Tbox.SshServer/devices/control.mjs';

const sha = value => createHash('sha256').update(value).digest('hex');
const opaque = () => randomBytes(32).toString('base64url');

function fixture(t) {
  const origin = 'https://login.invalid';
  const ownerId = randomUUID();
  const registry = openRegistry({databasePath: ':memory:', ownerId});
  t.after(() => registry.close());
  const nav = opaque();
  const network = {
    async nodes() { return [{id: '1', address: '100.64.0.1', online: true}]; },
    async remove() { throw Error('offline'); },
  };
  const control = openControl({
    registry, network, origin, navTokenHash: sha(nav),
    identity: {isLinkedSubject: s => s === 'github:123', getOwnerProfile: () => ({ownerId})},
  });
  function enroll(id) {
    const peer = {ownerId,networkNodeId: id,credentialId: opaque()};
    const token = opaque();
    const sessionId = randomUUID();
    const expires = Date.now()+60000;
    registry.reserve(sessionId,expires);
    registry.assign(sessionId,id,expires);
    const info = registry.enroll(peer,'mac'+id,{
      keyId:id,sessionId,name:'Mac '+id,platform:'macOS',tokenHash:sha(token),
    });
    return {peer,token,id:info.deviceId};
  }
  const source = enroll('1');
  const target = enroll('2');
  const grant = {systemAccountId:'501',hostKeyId:opaque(),unattended:false};
  const enable = () => registry.configureReceiver(target.peer, grant, registry.directory(target.peer).revision,
    {name:'Mac 2',alias:'mac2',loginName:'local'});
  const post = async (body, authorization = 'TboxNav '+nav, path = 'nav') => {
    const result = await control.handler(new Request(origin+'/device/'+path, {
      method:'POST',headers:{origin,authorization,'content-type':'application/json'},
      body: JSON.stringify({subject:'github:123',...body}),
    }));
    return {status:result.status,...await result.json()};
  };
  return {registry,network,source,target,enable,post};
}

test('NAV requires the bound identity and distinct secret, redacts devices and cannot grant a new receiver', async t => {
  const {post,registry,source,target,enable,network} = fixture(t);
  const deviceId = target.id;
  assert.equal((await post({action:'list'},'Bearer '+source.token)).status,403);
  assert.equal((await post({action:'list'},'TboxNav '+opaque())).status,403);
  assert.equal((await post({action:'list',subject:'github:999'})).status,403);
  const list = await post({action:'list'});
  assert.equal(list.status,200);
  assert.equal(list.devices[0].online,true);
  assert.deepEqual(Object.keys(list.devices[0]).sort(),['alias','deviceId','lastSeen','name','online','platform','receive']);
  assert.equal((await post({action:'resume',deviceId,revision:list.revision})).status,409);
  const revision = enable();
  assert.equal((await post({action:'edit',deviceId,revision,name:'name',alias:'mac1'})).status,409);
  assert.equal((await post({action:'edit',deviceId,revision,name:'name',alias:'bad host'})).status,400);
  const edited = await post({action:'edit',deviceId,revision,name:'书房',alias:'office'});
  assert.equal(edited.status,200);
  assert.equal(registry.directory(source.peer).devices.find(d=>d.deviceId===deviceId).name,'书房');
  assert.equal((await post({action:'pause',deviceId,revision})).status,409);
  const paused = await post({action:'pause',deviceId,revision:edited.revision});
  assert.equal(paused.status,200);
  assert.throws(()=>registry.snapshot(target.peer,'501'));
  assert.equal(registry.directory(source.peer).devices.find(d=>d.deviceId===deviceId).hostKey,null);
  assert.equal(registry.list(source.peer).devices.find(d=>d.deviceId===deviceId).acceptsConnections,false);
  const resumed = await post({action:'resume',deviceId,revision:paused.revision});
  assert.equal(resumed.status,200);
  assert.equal(registry.snapshot(target.peer,'501').sources.length,1);
  network.nodes = async () => { throw Error('unavailable'); };
  assert.equal((await post({action:'list'})).devices[0].online,null);
  const removed = await post({action:'remove',deviceId,revision:resumed.revision});
  assert.equal(removed.cleanupPending,true);
  assert.throws(()=>registry.authenticate(sha(target.token)));
});

test('transport records are bound to the reporting device and close only on acknowledgement', async t => {
  const {source,target,post,enable} = fixture(t);
  enable();
  const report = {channelId:randomUUID(),targetId:target.id,ended:false,path:'direct',latency:20};
  const send = (body,token=source.token) => post(body,'Bearer '+token,'channel');
  assert.equal((await send(report)).disconnect,false);
  assert.equal((await send({...report,targetId:source.id},target.token)).status,400);
  assert.equal((await post({action:'history'})).records[0].source,source.id);
  assert.equal((await post({action:'disconnect',channelId:report.channelId})).requested,true);
  assert.equal((await post({action:'history'})).records[0].state,'stopping');
  assert.equal((await send(report)).disconnect,true);
  assert.equal((await send({...report,ended:true,path:null,latency:null})).status,200);
  const {records} = await post({action:'history'});
  assert.equal(records[0].state,'ended');
  assert.equal(records[0].latency,20);
  assert.equal((await send(report)).status,400);
});

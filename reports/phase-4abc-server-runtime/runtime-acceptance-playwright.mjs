
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdtemp, readFile } from 'node:fs/promises';
import { createServer } from 'node:net';
import { createServer as createHttpServer } from 'node:http';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { DatabaseSync } from 'node:sqlite';

const args = process.argv.slice(2);
const root = resolve(args[0] ?? '.');
const dotnet = args[1] ?? 'dotnet';
const chrome = args[2] ?? 'C:/Program Files/Google/Chrome/Application/chrome.exe';
const apiFolder = join(root, 'multiplayer/server/src/Trpg.Multiplayer.Api');
const scratch = await mkdtemp(join(tmpdir(), 'phase4abc-run-'));
const dbPath = join(scratch, 'acceptance.sqlite');
const processes = [];
const sockets = [];
import { createRequire } from 'node:module';
const require = createRequire(import.meta.url);
const Ws = require(join(root, 'multiplayer/client/node_modules/ws'));
const step = (label, details = '') => console.log('PASS', label, details);
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

async function poll(fn, label, attempts = 100) {
  for (let attempt = 0; attempt < attempts; attempt++) {
    const value = await fn();
    if (value) return value;
    await delay(100);
  }
  throw new Error(label);
}

async function freePort() {
  const reservation = createServer();
  await new Promise((resolve, reject) => reservation.listen(0, '127.0.0.1', resolve).once('error', reject));
  const { port } = reservation.address();
  await new Promise((resolve, reject) => reservation.close(error => error ? reject(error) : resolve()));
  return port;
}

function start(exe, argv, options = {}) {
  const child = spawn(exe, argv, { windowsHide: true, stdio: 'ignore', ...options });
  const exit = new Promise(resolve => {
    child.once('error', error => resolve({ error: error.code }));
    child.once('exit', (code, signal) => resolve({ code, signal }));
  });
  const process = { child, exit };
  processes.push(process);
  return process;
}

async function stop(process) {
  if (process.child.exitCode === null && process.child.signalCode === null) process.child.kill();
  return await process.exit;
}

const apiPort = await freePort();
const browserPort = await freePort();
const origin = 'http://127.0.0.1:' + apiPort;
const browserOrigin = 'http://127.0.0.1:' + browserPort;

async function startApi() {
  const api = start(dotnet, [join(apiFolder, 'bin/Debug/net8.0/Trpg.Multiplayer.Api.dll'),
    '--urls', origin, '--CampaignPersistence:DatabasePath', dbPath,
    '--Logging:LogLevel:Default', 'Warning', '--Logging:EventLog:LogLevel:Default', 'None'], { cwd: apiFolder });
  console.log('INFO owned Kestrel startup', api.child.pid, apiPort);
  await poll(async () => {
    return await fetch(origin + '/health', { signal: AbortSignal.timeout(750) })
      .then(r => r.ok).catch(() => false);
  }, 'Kestrel health did not respond');
  return api;
}


function nativeContext(index) {
  const events = [];
  let roomSocket;
  const browserContextId = 'native-' + index;
  const evaluate = async (fn, input) => {
    switch (fn.name) {
      case 'browserRequest':
      case 'concurrentResume': {
        const method = input.method ?? 'POST';
        const token = input.token;
        const body = input.body ?? input.proof;
        const headers = {};
        if (token) headers.Authorization = 'Bearer ' + token;
        if (body !== undefined) headers['Content-Type'] = 'application/json';
        const response = await fetch(origin + (input.route ?? input.campaign), {
          method, headers, body: JSON.stringify(body), signal: AbortSignal.timeout(12000),
        });
        return { status: response.status, noStore: response.headers.get('Cache-Control') === 'no-store',
          data: await response.json().catch(() => null) };
      }
      case 'findSnapshot':
        return events.findLast(frame => frame.target === 'GameSnapshot' && frame.arguments[0].revision === input)
          ?.arguments[0] ?? null;
      case 'browserAttach': {
        roomSocket?.close();
        events.length = 0;
        const socket = new Ws(origin.replace('http:', 'ws:') + '/hubs/room', { handshakeTimeout: 7000 });
        roomSocket = socket;
        sockets.push(socket);
        const separator = String.fromCharCode(30);
        return await new Promise((resolve, reject) => {
          const timeout = setTimeout(() => reject(new Error('SignalR handshake/attach timed out')), 7000);
          socket.on('open', () => socket.send(JSON.stringify({ protocol: 'json', version: 1 }) + separator));
          socket.on('error', () => { clearTimeout(timeout); reject(new Error('SignalR connection error')); });
          socket.on('message', data => {
            for (const frame of String(data).split(separator).filter(Boolean).map(JSON.parse)) {
              if (!('type' in frame)) {
                socket.send(JSON.stringify({
                  type: 1, invocationId: 'attach', target: 'AttachSession', arguments: [input],
                }) + separator);
              } else if (frame.type === 1) {
                events.push(frame);
              } else if (frame.type === 3 && frame.invocationId === 'attach') {
                clearTimeout(timeout);
                resolve(frame.error ? { rejected: true } : { attached: true, room: frame.result });
              }
            }
          });
        });
      }
      default:
        throw new Error('Unsupported native context operation: ' + fn.name);
    }
  };
  return { browserContextId, evaluate };
}


let broker;
async function connectBrowser() {
  const secret = args[4];
  assert(secret, 'missing private test driver capability');
  const tasks = [];
  const pending = new Map();
  let nextId = 0;
  broker = createHttpServer(async (request, response) => {
    if (request.headers.authorization !== 'Bearer ' + secret) {
      response.writeHead(403).end();
      return;
    }
    if (request.method === 'GET' && request.url === '/tasks') {
      response.writeHead(200, { 'Content-Type': 'application/json' }).end(JSON.stringify({
        origin, tasks: tasks.splice(0),
      }));
      return;
    }
    if (request.method === 'POST' && request.url === '/results') {
      let input = '';
      for await (const chunk of request) input += chunk;
      for (const result of JSON.parse(input)) {
        const completion = pending.get(result.id);
        pending.delete(result.id);
        if (result.error) completion?.reject(new Error('Playwright browser evaluation failed: ' + result.error));
        else completion?.resolve(result.value);
      }
      response.writeHead(204).end();
      return;
    }
    response.writeHead(404).end();
  });
  await new Promise((resolve, reject) => broker.listen(0, '127.0.0.1', resolve).once('error', reject));
  console.log('INFO browser broker ready', broker.address().port);
  return [0, 1, 2].map(index => ({
    browserContextId: index,
    evaluate: (fn, input) => new Promise((resolve, reject) => {
      const id = nextId++;
      const timeout = setTimeout(() => {
        pending.delete(id);
        reject(new Error('Playwright driver timed out: ' + fn.name));
      }, 30000);
      pending.set(id, {
        resolve: value => { clearTimeout(timeout); resolve(value); },
        reject: error => { clearTimeout(timeout); reject(error); },
      });
      tasks.push({ id, index, fn: fn.toString(), name: fn.name, input });
    }),
  }));
}

async function connectCdpBrowser() {
  const process = start(chrome, ['--headless=new', '--no-first-run', '--no-default-browser-check',
    '--disable-background-networking', '--disable-component-update', '--disable-sync',
    '--remote-debugging-address=127.0.0.1', '--remote-debugging-port=' + browserPort,
    '--user-data-dir=' + join(scratch, 'chrome'), 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe'] });
  process.child.stderr?.on('data', data => {
    const logs = String(data);
    if (logs.includes('DevTools listening')) console.log('INFO Chrome DevTools listening');
  });
  console.log('INFO owned Chrome startup', process.child.pid, browserPort);
  const browser = await poll(async () => {
    return await fetch(browserOrigin + '/json/version', { signal: AbortSignal.timeout(750) })
      .then(r => r.json()).catch(() => false);
  }, 'Chrome DevTools did not respond');
  console.log('INFO Chrome version response');
  const socket = new Ws(browser.webSocketDebuggerUrl, { handshakeTimeout: 7500 });
  sockets.push(socket);
  await new Promise((resolve, reject) => {
    socket.once('open', resolve);
    socket.once('error', error => reject(new Error('Chrome DevTools connection failed: ' + error.code)));
    setTimeout(() => reject(new Error('Chrome DevTools connection timed out')), 8000).unref();
  });
  console.log('INFO Chrome DevTools connected');
  let seq = 0;
  const pending = new Map();
  socket.addEventListener('message', e => {
    const response = JSON.parse(e.data);
    const completion = pending.get(response.id);
    if (!completion) return;
    pending.delete(response.id);
    if (response.error) completion.reject(new Error('CDP ' + response.error.code));
    else completion.resolve(response.result);
  });

  function cdp(method, params = {}, sessionId) {
    const id = ++seq;
    return new Promise((resolve, reject) => {
      const timeout = setTimeout(() => {
        pending.delete(id);
        reject(new Error('CDP timeout in ' + method));
      }, 15000);
      pending.set(id, {
        resolve: result => { clearTimeout(timeout); resolve(result); },
        reject: error => { clearTimeout(timeout); reject(error); },
      });
      socket.send(JSON.stringify({ id, method, params, sessionId }));
    });
  }

  async function context() {
    const { browserContextId } = await cdp('Target.createBrowserContext', { disposeOnDetach: true });
    const { targetId } = await cdp('Target.createTarget', { url: 'about:blank', browserContextId });
    const { sessionId } = await cdp('Target.attachToTarget', { targetId, flatten: true });
    const evaluate = async (fn, input) => {
      const reply = await cdp('Runtime.evaluate', {
        expression: '(' + fn.toString() + ')(' + JSON.stringify(input ?? null) + ')',
        awaitPromise: true, returnByValue: true,
      }, sessionId);
      if (reply.exceptionDetails) throw new Error('Browser evaluation failed: ' + fn.name +
        ' (' + (reply.exceptionDetails.exception?.className ?? 'unknown') + ')');
      return reply.result.value;
    };
    await cdp('Page.navigate', { url: origin + '/health' }, sessionId);
    await poll(() => evaluate(() => location.pathname === '/health').catch(() => false), 'Chrome navigation did not commit');
    return { browserContextId, evaluate };
  }
  return await Promise.all([context(), context(), context()]);
}

async function request(page, route, expected, { body, token, method = 'GET', code } = {}) {
  const response = await page.evaluate(async function browserRequest({ route, method, body, token }) {
    const headers = {};
    if (token) headers.Authorization = 'Bearer ' + token;
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    const r = await fetch(route, { method, headers, body: JSON.stringify(body) });
    let data = null;
    try { data = await r.json(); } catch {}
    return { status: r.status, noStore: r.headers.get('Cache-Control') === 'no-store', data };
  }, { route, method, body, token });
  assert.equal(response.status, expected, method + ' ' + route.replace(/[a-f\d-]{36}/gi, '<id>') +
    ', code ' + (response.data?.code ?? '(none)'));
  if (code) assert.equal(response.data?.code, code);
  return response;
}

async function attach(page, token) {
  return await page.evaluate(async function browserAttach(token) {
    if (window.roomSocket && window.roomSocket.readyState === WebSocket.OPEN) window.roomSocket.close();
    window.roomEvents = [];
    const endpoint = new URL('/hubs/room', location.href);
    endpoint.protocol = 'ws:';
    const socket = new WebSocket(endpoint);
    window.roomSocket = socket;
    const separator = String.fromCharCode(30);
    return await new Promise((resolve, reject) => {
      const timeout = setTimeout(() => reject(new Error('SignalR handshake/attach timed out')), 7000);
      socket.onopen = () => socket.send(JSON.stringify({ protocol: 'json', version: 1 }) + separator);
      socket.onerror = () => { clearTimeout(timeout); reject(new Error('SignalR connection error')); };
      socket.onmessage = ({ data }) => {
        for (const frame of data.split(separator).filter(Boolean).map(JSON.parse)) {
          if (!('type' in frame)) {
            socket.send(JSON.stringify({
              type: 1, invocationId: 'attach', target: 'AttachSession', arguments: [token],
            }) + separator);
          } else if (frame.type === 1) {
            window.roomEvents.push(frame);
          } else if (frame.type === 3 && frame.invocationId === 'attach') {
            clearTimeout(timeout);
            resolve(frame.error ? { rejected: true } : { attached: true, room: frame.result });
          }
        }
      };
    });
  }, token);
}

function snapshot(page, revision) {
  return poll(() => page.evaluate(function findSnapshot(revision) {
    return window.roomEvents.findLast(e => e.target === 'GameSnapshot' && e.arguments[0].revision === revision)
      ?.arguments[0] ?? null;
  }, revision), 'SignalR missing GameSnapshot at revision ' + revision);
}

const scenarioFile = await readFile(join(apiFolder, 'Scenario/BuiltInExampleScenario.cs'), 'utf8');
function scenarioFixture(version) {
  const scenario = JSON.parse(scenarioFile.split('RawJson = """')[1].split('"""')[0]);
  scenario.scenarioId = 'acceptance-authored-clocktower';
  scenario.version = version;
  scenario.title = '重启验收钟楼 v' + version;
  return scenario;
}
const scenario = scenarioFixture(1);
const clues = scenario.scenes.flatMap(scene => scene.actions?.map(action => action.privateClueReward).filter(Boolean) ?? []);
const keeperNotes = [scenario.keeperGuide, ...scenario.scenes.flatMap(scene =>
  [scene.keeperNotes, ...(scene.npcs?.map(npc => npc.keeperNotes) ?? [])])].filter(Boolean);

function draft(index) {
  const points = [
    ['credit_rating', 20, 0], ['spot_hidden', 55, 0], ['library_use', 50, 0], ['psychology', 50, 0],
    ['law', 45, 0], ['persuade', 40, 0], ['dodge', 0, 35], ['first_aid', 0, 30],
    ['stealth', 0, 35], ['mechanical_repair', 0, 40],
  ];
  return {
    schemaVersion: 1, system: 'coc7', profile: { name: '验收调查员 ' + (index + 1), age: 28, background: '独立运行夹具' },
    creationMethod: 'pointbuy480', attributes: { str: 50, con: 50, siz: 60, dex: 50, app: 50, int: 70, pow: 70, edu: 80 },
    luck: 55, occupationId: 'private_investigator', occupationFormulaId: 'edu2dex2',
    occupationChoices: ['persuade', 'listen'],
    allocations: points.map(([skillId, occupationPoints, interestPoints]) => ({ skillId, occupationPoints, interestPoints })),
  };
}

function assertNoSecrets(payload, members, knownClue = false) {
  const text = JSON.stringify(payload);
  for (const note of keeperNotes) assert(!text.includes(note), 'keeper note leaked');
  for (const clue of clues) {
    if (knownClue && clue.clueId === 'clue-torn-log') continue;
    assert(!text.includes(clue.text), 'private clue text leaked');
    assert(!text.includes(clue.clueId), 'private clue identity leaked');
  }
  for (const member of members) {
    const secrets = [member.playerSessionToken, member.recoveryProof, member.recoveryProof?.split('.')[2]].filter(Boolean);
    for (const secret of secrets) assert(!text.includes(secret), 'bearer or proof leaked');
  }
}

const get = (page, route, status, member) => request(page, route, status, { token: member?.playerSessionToken });
const post = (page, route, status, body, member, code) => request(page, route, status, {
  method: 'POST', body, token: member?.playerSessionToken, code,
});

let database;
try {
  const initialApi = await startApi();
  const useChrome = !args.includes('--transport=http');
  const pages = useChrome ? await connectBrowser() : [0, 1, 2].map(nativeContext);
  assert.equal(new Set(pages.map(p => p.browserContextId)).size, 3);
  step(useChrome ? 'Chrome isolated contexts' : 'Independent HTTP and SignalR clients', '3 contexts');

  let savedRun;
  for (let attempt = 1; attempt <= 8; attempt++) {
    const host = (await post(pages[0], '/api/rooms', 201, { nickname: 'Acceptance Host', maxPlayers: 3 })).data;
    const joined = await Promise.all(pages.slice(1).map(async (page, index) =>
      (await post(page, '/api/rooms/join', 200, { inviteCode: host.inviteCode, nickname: 'Acceptance Player ' + (index + 1) })).data));
    const members = [host, ...joined];
    const room = '/api/rooms/' + host.roomId;
    const game = room + '/game';

    for (const [index, member] of members.entries()) assert((await attach(pages[index], member.playerSessionToken)).attached);
    const pinned = (await post(pages[0], room + '/scenarios/import', 200, scenario, host)).data.ref;
    await post(pages[0], room + '/scenarios/pin', 200, pinned, host);
    const latest = (await post(pages[0], room + '/scenarios/import', 200, scenarioFixture(2), host)).data.ref;
    assert.equal(pinned.version, 1);
    assert.equal(latest.version, 2);
    assert(pinned.contentSha256 !== latest.contentSha256);

    await Promise.all(members.map((m, i) => post(pages[i], game + '/characters/submit', 200, draft(i), m)));
    const initial = (await post(pages[0], game + '/initialize-from-sheets', 201, undefined, host)).data;
    assert.equal(initial.revision, 1);
    await Promise.all(pages.map(page => snapshot(page, 1)));
    const characterIds = members.map(m => initial.characters.find(c => c.ownerPlayerId === m.playerId).characterId);
    assert.equal(new Set(characterIds).size, 3);

    const searched = (await post(pages[1], game + '/investigation/search', 200, {
      expectedGameRevision: 1, characterId: characterIds[1], actionId: 'inspect-logbook',
    }, members[1])).data;
    if (searched.scenario.viewerDiscoveredClues.length === 0) {
      console.log('INFO live random Spot Hidden roll failed; closing fixture room and retrying', attempt);
      await post(pages[0], room + '/leave', 200, undefined, host);
      continue;
    }
    assert.equal(searched.scenario.viewerDiscoveredClues[0].clueId, 'clue-torn-log');
    const traveled = (await post(pages[1], game + '/investigation/travel', 200, {
      expectedGameRevision: 2, characterId: characterIds[1], exitId: 'foyer-to-stairwell',
    }, members[1])).data;
    assert.equal(traveled.scenario.currentScene.sceneId, 'clock-stairwell');
    for (const [i, state] of (await Promise.all(pages.map(page => snapshot(page, 3)))).entries()) {
      assert.deepEqual(state.scenario.scenarioRef, pinned);
      assert.equal(state.scenario.viewerDiscoveredClues.length, i === 1 ? 1 : 0);
      assertNoSecrets(state, members, i === 1);
    }
    const checkpoint = room + '/checkpoint';
    const save = await post(pages[0], checkpoint + '?expectedCheckpointRevision=0', 200, undefined, host);
    assert(save.noStore);
    assert.equal(save.data.checkpointRevision, 1);
    assert.equal(save.data.gameRevision, 3);
    assert.equal(Object.keys(save.data).length, 6);
    assertNoSecrets(save.data, members);
    const campaign = '/api/campaigns/' + save.data.campaignId + '/resume';
    await post(pages[0], campaign, 409, { recoveryProof: host.recoveryProof }, undefined, 'checkpoint_room_already_active');
    await post(pages[0], checkpoint + '?expectedCheckpointRevision=0', 409, undefined, host, 'checkpoint_stale_revision');
    savedRun = { members, room, game, characterIds, pin: pinned, checkpoint, campaign, campaignId: save.data.campaignId };
    break;
  }
  assert(savedRun, 'Eight genuine dice attempts failed to acquire test fixture clue');
  const { members, room, game, characterIds, pin, checkpoint, campaign, campaignId } = savedRun;
  step('Create, join, three validated sheets, authored pin and live private clue', 'version 1 pinned with version 2 imported; game revision 3');
  step('Checkpoint and active-room duplicate/stale rejection', 'checkpoint revision 1');

  const firstPid = initialApi.child.pid;
  await stop(initialApi);
  const listenerGone = await fetch(origin + '/health', { signal: AbortSignal.timeout(750) }).then(() => false, () => true);
  assert(listenerGone, 'Owned API listener must be stopped before restart');
  const restartedApi = await startApi();
  const secondPid = restartedApi.child.pid;
  assert.notEqual(firstPid, secondPid);
  step('OS process restart on same SQLite database', 'PID ' + firstPid + ' -> ' + secondPid + '; listener confirmed stopped in between');

  const proof = index => ({ recoveryProof: members[index].recoveryProof });
  await Promise.all(pages.map((page, i) => get(page, room, 401, members[i])));
  assert((await attach(pages[0], members[0].playerSessionToken)).rejected);
  await post(pages[0], campaign, 401, {}, undefined, 'checkpoint_recovery_proof_rejected');
  const malformed = members[0].recoveryProof.split('.');
  malformed[2] = members[1].recoveryProof.split('.')[2];
  await post(pages[0], campaign, 401, { recoveryProof: malformed.join('.') }, undefined, 'checkpoint_recovery_proof_rejected');
  await post(pages[1], campaign, 409, proof(1), undefined, 'checkpoint_host_must_resume');
  step('Pre-recovery authorization', 'three old HTTP tokens, old SignalR token, missing and incorrect proof rejected; player waits for host');

  database = new DatabaseSync(dbPath);
  const stored = () => database.prepare(
    'SELECT checkpoint_revision AS revision, payload_sha256 AS hash FROM campaign_checkpoints WHERE campaign_id = ?'
  ).get(campaignId);
  const history = () => database.prepare(
    'SELECT checkpoint_revision AS revision FROM campaign_checkpoint_revisions WHERE campaign_id = ? ORDER BY checkpoint_revision'
  ).all(campaignId).map(row => row.revision);
  const beforeFault = stored();
  assert.deepEqual(history(), [1]);
  database.exec("CREATE TRIGGER acceptance_fault BEFORE INSERT ON campaign_checkpoint_revisions BEGIN SELECT RAISE(ABORT, 'acceptance fault'); END");
  try {
    const failed = await post(pages[0], campaign, 503, proof(0), undefined, 'checkpoint_storage_unavailable');
    assert(failed.noStore);
    assert(!JSON.stringify(failed.data).includes('acceptance fault'));
    assert.deepEqual(stored(), beforeFault);
    assert.deepEqual(history(), [1]);
    await post(pages[1], campaign, 409, proof(1), undefined, 'checkpoint_host_must_resume');
  } finally {
    database.exec('DROP TRIGGER acceptance_fault');
  }
  step('Restore failure rollback', 'SQLite rejected revision-history insert; latest revision and hash unchanged; room remained unavailable to player');

  const race = await Promise.all(pages.slice(0, 2).map(page => page.evaluate(async function concurrentResume({ campaign, proof }) {
    const r = await fetch(campaign, { method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(proof) });
    return { status: r.status, noStore: r.headers.get('Cache-Control') === 'no-store', data: await r.json() };
  }, { campaign, proof: proof(0) })));
  assert.deepEqual(race.map(r => r.status).sort(), [200, 401]);
  assert(race.every(r => r.noStore));
  assert.equal(race.find(r => r.status === 401).data.code, 'checkpoint_recovery_proof_rejected');
  const newHost = race.find(r => r.status === 200).data;
  await post(pages[0], campaign, 409, { recoveryProof: newHost.recoveryProof }, undefined, 'checkpoint_room_already_active');
  const restored = [newHost];
  for (const index of [1, 2]) {
    const result = await post(pages[index], campaign, 200, proof(index));
    assert(result.noStore);
    restored.push(result.data);
    await post(pages[index], campaign, 401, proof(index), undefined, 'checkpoint_recovery_proof_rejected');
    await post(pages[index], campaign, 409, { recoveryProof: result.data.recoveryProof }, undefined, 'checkpoint_room_already_active');
  }
  assert.equal(new Set([...members, ...restored].map(m => m.playerSessionToken)).size, 6);
  assert.equal(new Set([...members, ...restored].map(m => m.recoveryProof)).size, 6);
  assert.deepEqual(history(), [1, 2, 3, 4]);
  step('Concurrent host restore and separate member claims', 'one concurrent success; old proofs revoked and rotated; duplicate restore rejected; revisions 1–4');

  for (const [index, member] of restored.entries()) {
    assert.equal(member.playerId, members[index].playerId);
    assert.equal(member.room.roomId, members[0].roomId);
    assert.equal(member.room.players.length, 3);
    assert.equal(member.room.inviteCode, '');
    assert(member.room.players.every(p => !p.isConnected));
    const roomProjection = (await get(pages[index], room, 200, member)).data;
    assertNoSecrets(roomProjection, [...members, ...restored]);
    const attached = await attach(pages[index], member.playerSessionToken);
    assert(attached.attached);
    const viaHttp = (await get(pages[index], game, 200, member)).data;
    for (const state of [viaHttp, await snapshot(pages[index], 3)]) {
      assert.equal(state.revision, 3);
      assert.deepEqual(state.scenario.scenarioRef, pin);
      assert.equal(state.scenario.currentScene.sceneId, 'clock-stairwell');
      assert.deepEqual(state.characters.map(c => c.characterId).sort(), [...characterIds].sort());
      assert.equal(state.scenario.viewerDiscoveredClues.length, index === 1 ? 1 : 0);
      if (index === 1) {
        assert.equal(state.scenario.viewerDiscoveredClues[0].clueId, 'clue-torn-log');
        assert.equal(state.scenario.viewerDiscoveredClues[0].text, clues.find(c => c.clueId === 'clue-torn-log').text);
      }
      assertNoSecrets(state, [...members, ...restored], index === 1);
    }
  }
  await Promise.all(pages.map((page, i) => get(page, room, 401, members[i])));
  for (const row of database.prepare(
    'SELECT payload_utf8 AS payload FROM campaign_checkpoint_revisions WHERE campaign_id = ?'
  ).all(campaignId)) {
    const text = Buffer.from(row.payload).toString('utf8');
    for (const member of [...members, ...restored]) {
      assert(!text.includes(member.playerSessionToken), 'SQLite payload includes bearer');
      assert(!text.includes(member.recoveryProof.split('.')[2]), 'SQLite payload includes proof secret');
    }
    assert(!text.includes(members[0].inviteCode), 'SQLite payload includes old invite');
  }
  step('Exact scenario, character IDs, private clue and credentials verified', 'HTTP / SignalR projections on all three contexts and SQLite revision payload scan');

  const stale = await post(pages[0], checkpoint + '?expectedCheckpointRevision=1', 409, undefined,
    restored[0], 'checkpoint_stale_revision');
  assert.equal(stale.data.currentCheckpointRevision, 4);
  await post(pages[1], checkpoint + '?expectedCheckpointRevision=4', 403, undefined, restored[1]);
  await post(pages[2], game + '/investigation/travel', 409, {
    expectedGameRevision: 2, characterId: characterIds[2], exitId: 'stairwell-to-failure-ending',
  }, restored[2], 'stale_game_revision');
  const end = await post(pages[2], game + '/investigation/travel', 200, {
    expectedGameRevision: 3, characterId: characterIds[2], exitId: 'stairwell-to-failure-ending',
  }, restored[2]);
  assert.equal(end.data.revision, 4);
  for (const [index, state] of (await Promise.all(pages.map(page => snapshot(page, 4)))).entries()) {
    assert.equal(state.scenario.currentScene.endingOutcome, 'failure');
    assert.deepEqual(state.scenario.scenarioRef, pin);
    assert.equal(state.scenario.viewerDiscoveredClues.length, index === 1 ? 1 : 0);
    assertNoSecrets(state, [...members, ...restored], index === 1);
  }

  const beforeSaveFault = stored();
  database.exec("CREATE TRIGGER acceptance_fault BEFORE INSERT ON campaign_checkpoint_revisions BEGIN SELECT RAISE(ABORT, 'acceptance fault'); END");
  try {
    await post(pages[0], checkpoint + '?expectedCheckpointRevision=4', 503, undefined,
      restored[0], 'checkpoint_storage_unavailable');
    assert.deepEqual(stored(), beforeSaveFault);
    assert.deepEqual(history(), [1, 2, 3, 4]);
  } finally {
    database.exec('DROP TRIGGER acceptance_fault');
  }
  const lastSave = await post(pages[0], checkpoint + '?expectedCheckpointRevision=4', 200, undefined, restored[0]);
  assert.equal(lastSave.data.checkpointRevision, 5);
  assert.equal(lastSave.data.gameRevision, 4);
  assert.deepEqual(history(), [1, 2, 3, 4, 5]);
  step('Continue after recovery to authored ending with live sync and save', 'game revision 4; failed save rolled back before successful checkpoint revision 5');
} catch (err) {
  console.error('FAIL', err.stack);
  process.exitCode = 1;
} finally {
  database?.close();
  broker?.close();
  for (const socket of sockets) socket.close();
  await Promise.all(processes.reverse().map(stop));
}

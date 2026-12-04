import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { readFileSync, readdirSync } from 'node:fs';
import { resolve } from 'node:path';
import type { GameSnapshot, RoomJoinedResponse, RoomSnapshot } from './contracts/rooms';
import { playerSessionStorageKey, savePlayerSession } from './state/sessionStorage';

const realtimeMocks = vi.hoisted(() => ({
  start: vi.fn<(token: string) => Promise<RoomSnapshot>>(),
  stop: vi.fn<() => Promise<void>>(),
  callbacks: null as null | {
    onSnapshot(snapshot: RoomSnapshot): void;
    onGameSnapshot(snapshot: GameSnapshot): void;
    onRoomClosed(): void;
    onStatus(status: 'disconnected' | 'connecting' | 'connected' | 'reconnecting'): void;
  },
}));

vi.mock('./realtime/roomConnection', () => ({
  createRoomConnection: vi.fn((callbacks) => {
    realtimeMocks.callbacks = callbacks;
    return {
      start: async (token: string) => {
        callbacks.onStatus('connected');
        return realtimeMocks.start(token);
      },
      stop: async () => {
        callbacks.onStatus('disconnected');
        return realtimeMocks.stop();
      },
    };
  }),
}));

import App from './App.vue';
import HomeView from './components/HomeView.vue';

const CAMPAIGN_ID = '15431224-9c8e-47a2-9ebb-447e4412fd08';
const ROOM_ID = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa';
const HOST_ID = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb';
const PLAYER_ID = 'cccccccc-cccc-cccc-cccc-cccccccccccc';
const HOST_PROOF_OLD = ['a'.repeat(32), 'b'.repeat(32), '1'.repeat(64)].join('.');
const HOST_PROOF_NEW = ['a'.repeat(32), 'b'.repeat(32), '2'.repeat(64)].join('.');
const PLAYER_PROOF_OLD = ['a'.repeat(32), 'c'.repeat(32), '3'.repeat(64)].join('.');
const PLAYER_PROOF_NEW = ['a'.repeat(32), 'c'.repeat(32), '4'.repeat(64)].join('.');

function makeRoom(): RoomSnapshot {
  return {
    roomId: ROOM_ID,
    inviteCode: 'NIGHT-42',
    hostPlayerId: HOST_ID,
    maxPlayers: 4,
    status: 'Open',
    revision: 5,
    players: [
      { playerId: HOST_ID, nickname: '房主甲', isHost: true, isReady: true, isConnected: true },
      { playerId: PLAYER_ID, nickname: '调查员乙', isHost: false, isReady: true, isConnected: false },
    ],
    aiConfiguration: null,
  };
}

function makeGameSnapshot(): GameSnapshot {
  return {
    roomId: ROOM_ID,
    revision: 7,
    status: 'Active',
    createdAt: '2026-12-04T00:00:00Z',
    characters: [
      {
        characterId: 'char-host',
        ownerPlayerId: HOST_ID,
        name: '房主调查员',
        checkValues: { spotHidden: 60 },
        health: { currentHp: 12, maxHp: 12, majorWound: false, unconscious: false, dying: false, dead: false, stabilized: false },
      },
      {
        characterId: 'char-player',
        ownerPlayerId: PLAYER_ID,
        name: '成员调查员',
        checkValues: {},
        health: null,
      },
    ],
    lastCheck: null,
    combat: null,
    investigation: null,
    scenario: null,
  };
}

function readClientProductionSource(directory: string): string {
  return readdirSync(directory, { withFileTypes: true })
    .flatMap((entry) => {
      const fullPath = resolve(directory, entry.name);
      if (entry.isDirectory()) return [readClientProductionSource(fullPath)];
      if (!entry.name.endsWith('.ts') && !entry.name.endsWith('.vue')) return [];
      if (entry.name.endsWith('.test.ts')) return [];
      return [readFileSync(fullPath, 'utf8')];
    })
    .join('\n');
}

describe('App recovery integration workflow', () => {
  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
    realtimeMocks.callbacks = null;
    realtimeMocks.start.mockReset().mockResolvedValue(makeRoom());
    realtimeMocks.stop.mockReset().mockResolvedValue(undefined);
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('provides accessible host/player role distinction without altering the server resume payload', async () => {
    const fetcher = vi.fn().mockImplementation((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/resume')) {
        const body: RoomJoinedResponse = {
          playerId: PLAYER_ID,
          playerSessionToken: 'player-fresh-token',
          room: makeRoom(),
          recoveryProof: PLAYER_PROOF_NEW,
        };
        return Promise.resolve(Response.json(body));
      }
      if (url.endsWith('/game')) {
        return Promise.resolve(Response.json(makeGameSnapshot()));
      }
      if (url.endsWith('/narrative')) {
        return Promise.resolve(Response.json({
          roomId: ROOM_ID,
          gameRevision: 7,
          entries: [],
          batch: { state: 'idle', baseRevision: 7, declarationCount: 0, hasSubmitted: false, canSubmit: false, canGenerate: false },
        }));
      }
      return Promise.resolve(Response.json({}));
    });
    vi.stubGlobal('fetch', fetcher);

    const wrapper = mount(App);
    await flushPromises();

    expect(wrapper.get('[data-testid="recovery-role-guidance"]').text()).toContain('房主恢复顺序');
    expect(wrapper.get('[data-testid="resume-submit"]').text()).toContain('以房主身份恢复战役');

    await wrapper.get('[data-testid="recovery-role-player"]').setValue(true);
    expect(wrapper.get('[data-testid="recovery-role-guidance"]').text()).toContain('原成员恢复顺序');
    expect(wrapper.get('[data-testid="recovery-role-guidance"]').text()).toContain('房主已完成恢复');
    expect(wrapper.get('[data-testid="resume-submit"]').text()).toContain('以原成员身份恢复加入');

    await wrapper.get('#campaign-id').setValue(`  ${CAMPAIGN_ID}  `);
    await wrapper.get('#recovery-proof').setValue(`  ${PLAYER_PROOF_OLD}  `);
    await wrapper.get('[data-testid="resume-campaign-form"]').trigger('submit');
    await flushPromises();

    const resumeCall = fetcher.mock.calls.find(([url]) => String(url).endsWith('/resume'));
    expect(resumeCall).toBeDefined();
    expect(resumeCall![0]).toBe(`/api/campaigns/${CAMPAIGN_ID}/resume`);
    expect(JSON.parse(String(resumeCall![1]?.body))).toEqual({ recoveryProof: PLAYER_PROOF_OLD });
    expect(resumeCall![1]?.headers).not.toHaveProperty('Authorization');

    expect(wrapper.text()).toContain('NIGHT-42');
    expect(wrapper.get('[data-testid="session-status-banner"]').text()).toContain('已重新加入恢复后的战役并建立新会话');
    expect(wrapper.get('[data-testid="recovery-proof-card"]').text()).toContain('原成员私密恢复凭证');
    expect(wrapper.find('[data-testid="host-checkpoint-panel"]').exists()).toBe(false);
    expect(realtimeMocks.start).toHaveBeenCalledWith('player-fresh-token');

    const storedRaw = sessionStorage.getItem(playerSessionStorageKey) ?? '';
    expect(storedRaw).toContain('player-fresh-token');
    expect(storedRaw).not.toContain(PLAYER_PROOF_OLD);
    expect(storedRaw).not.toContain(PLAYER_PROOF_NEW);
    expect(localStorage.length).toBe(0);
  });

  it('validates campaign ID and recovery proof formats, rejects all-zero GUIDs, and never echoes proof text', async () => {
    const fetcher = vi.fn();
    vi.stubGlobal('fetch', fetcher);

    const wrapper = mount(App);
    await flushPromises();

    await wrapper.get('#campaign-id').setValue('00000000-0000-0000-0000-000000000000');
    await wrapper.get('#recovery-proof').setValue(HOST_PROOF_OLD);
    await wrapper.get('[data-testid="resume-campaign-form"]').trigger('submit');
    expect(wrapper.get('[data-testid="campaign-id-error"]').text()).toContain('不能为全零');
    expect(wrapper.get('#campaign-id').attributes('aria-invalid')).toBe('true');
    expect(fetcher).not.toHaveBeenCalled();

    const badProof = `${'0'.repeat(32)}.${'b'.repeat(32)}.${'c'.repeat(64)}`;
    await wrapper.get('#campaign-id').setValue(CAMPAIGN_ID);
    await wrapper.get('#recovery-proof').setValue(badProof);
    await wrapper.get('[data-testid="resume-campaign-form"]').trigger('submit');
    expect(wrapper.get('[data-testid="recovery-proof-error"]').text()).toContain('个人恢复凭证格式无效');
    expect(wrapper.get('#recovery-proof').attributes('aria-invalid')).toBe('true');
    expect(wrapper.text()).not.toContain(badProof);
    expect(fetcher).not.toHaveBeenCalled();

    const uppercaseProof = HOST_PROOF_OLD.toUpperCase();
    await wrapper.get('#recovery-proof').setValue(uppercaseProof);
    await wrapper.get('[data-testid="resume-campaign-form"]').trigger('submit');
    expect(wrapper.get('[data-testid="recovery-proof-error"]').text()).toContain('小写十六进制');
    expect(wrapper.text()).not.toContain(uppercaseProof);
    expect(fetcher).not.toHaveBeenCalled();
  });

  it('prevents duplicate resume submissions while busy in both HomeView and App', async () => {
    const homeWrapper = mount(HomeView, { props: { busy: true, errorMessage: '' } });
    await homeWrapper.get('#campaign-id').setValue(CAMPAIGN_ID);
    await homeWrapper.get('#recovery-proof').setValue(HOST_PROOF_OLD);
    await homeWrapper.get('[data-testid="resume-campaign-form"]').trigger('submit');
    expect(homeWrapper.emitted('resume')).toBeUndefined();
    expect(homeWrapper.get<HTMLInputElement>('#recovery-proof').element.value).toBe(HOST_PROOF_OLD);

    let resolveResume!: (response: Response) => void;
    const fetcher = vi.fn().mockImplementation((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/resume')) {
        return new Promise<Response>((resolveResponse) => {
          resolveResume = resolveResponse;
        });
      }
      if (url.endsWith('/game')) return Promise.resolve(Response.json(makeGameSnapshot()));
      if (url.endsWith('/checkpoint')) return Promise.resolve(Response.json({ enabled: true, checkpoint: { campaignId: CAMPAIGN_ID, checkpointRevision: 2, gameRevision: 7 } }));
      if (url.endsWith('/combat/encounters')) return Promise.resolve(Response.json([]));
      if (url.endsWith('/narrative')) {
        return Promise.resolve(Response.json({
          roomId: ROOM_ID,
          gameRevision: 7,
          entries: [],
          batch: { state: 'idle', baseRevision: 7, declarationCount: 0, hasSubmitted: false, canSubmit: false, canGenerate: false },
        }));
      }
      return Promise.resolve(Response.json({}));
    });
    vi.stubGlobal('fetch', fetcher);

    const wrapper = mount(App);
    await flushPromises();

    await wrapper.get('#campaign-id').setValue(CAMPAIGN_ID);
    await wrapper.get('#recovery-proof').setValue(HOST_PROOF_OLD);
    await wrapper.get('[data-testid="resume-campaign-form"]').trigger('submit');

    expect(wrapper.get('[data-testid="resume-submit"]').attributes('disabled')).toBeDefined();
    expect(wrapper.get('[data-testid="resume-submit"]').attributes('aria-busy')).toBe('true');

    await wrapper.get('#recovery-proof').setValue(HOST_PROOF_OLD);
    await wrapper.get('[data-testid="resume-campaign-form"]').trigger('submit');
    const resumeCalls = fetcher.mock.calls.filter(([url]) => String(url).endsWith('/resume'));
    expect(resumeCalls).toHaveLength(1);

    resolveResume(Response.json({
      playerId: HOST_ID,
      playerSessionToken: 'host-fresh-token',
      room: makeRoom(),
      recoveryProof: HOST_PROOF_NEW,
    }));
    await flushPromises();

    expect(wrapper.text()).toContain('NIGHT-42');
    expect(wrapper.get('[data-testid="recovery-proof-rotated-notice"]').text()).toContain('旧恢复凭证已失效');
    expect(wrapper.html()).not.toContain(HOST_PROOF_OLD);
    expect(wrapper.html()).not.toContain(HOST_PROOF_NEW);

    await wrapper.get('[data-testid="recovery-proof-toggle"]').trigger('click');
    expect(wrapper.get<HTMLInputElement>('[data-testid="recovery-proof-value"]').element.value).toBe(HOST_PROOF_NEW);
    expect(wrapper.find('[data-testid="host-checkpoint-panel"]').exists()).toBe(true);
    expect(realtimeMocks.start).toHaveBeenCalledWith('host-fresh-token');
  });

  it.each([
    [401, 'checkpoint_recovery_proof_rejected', '恢复凭证无效、已更换或与战役编号不匹配'],
    [409, 'checkpoint_host_must_resume', '请先等待房主使用房主凭证恢复战役'],
    [409, 'checkpoint_stale_revision', '存档版本已变化'],
    [503, 'checkpoint_storage_unavailable', '服务器存档存储当前不可用或未启用持久化'],
    [409, 'checkpoint_room_already_active', '该房间或你的成员会话已在运行中'],
    [503, 'checkpoint_data_corrupted', '存档完整性校验失败'],
    [409, 'checkpoint_unsupported_combat_state', '暂不支持恢复的战斗或运行状态'],
    [409, 'checkpoint_unsupported_runtime_state', '暂不支持恢复的战斗或运行状态'],
  ] as const)('surfaces specific actionable Chinese error for %s %s without leaking server detail', async (status, code, expectedCopy) => {
    const fetcher = vi.fn().mockResolvedValueOnce(Response.json(
      { code, detail: 'internal-secret-stacktrace' },
      { status },
    ));
    vi.stubGlobal('fetch', fetcher);

    const wrapper = mount(App);
    await flushPromises();

    await wrapper.get('#campaign-id').setValue(CAMPAIGN_ID);
    await wrapper.get('#recovery-proof').setValue(HOST_PROOF_OLD);
    await wrapper.get('[data-testid="resume-campaign-form"]').trigger('submit');
    await flushPromises();

    expect(wrapper.get('[data-testid="home-error-banner"]').text()).toContain(expectedCopy);
    expect(wrapper.text()).not.toContain('internal-secret-stacktrace');
    expect(wrapper.text()).not.toContain(HOST_PROOF_OLD);
    expect(wrapper.get<HTMLInputElement>('#campaign-id').element.value).toBe(CAMPAIGN_ID);
    expect(wrapper.get<HTMLInputElement>('#recovery-proof').element.value).toBe('');
    expect(sessionStorage.length).toBe(0);
  });

  it('stays in the lobby with the rotated proof and starts realtime even if initial GET /game fails after resume', async () => {
    const fetcher = vi.fn().mockImplementation((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/resume')) {
        return Promise.resolve(Response.json({
          playerId: HOST_ID,
          playerSessionToken: 'host-fresh-token',
          room: makeRoom(),
          recoveryProof: HOST_PROOF_NEW,
        }));
      }
      if (url.endsWith('/game')) {
        return Promise.resolve(Response.json({ code: 'internal' }, { status: 503 }));
      }
      if (url.endsWith('/scenarios')) {
        return Promise.resolve(Response.json({ catalog: [], pinned: null }));
      }
      if (url.endsWith('/characters')) {
        return Promise.resolve(Response.json({ roomId: ROOM_ID, preparedPlayerIds: [], ownSheet: null }));
      }
      return Promise.resolve(Response.json({}));
    });
    vi.stubGlobal('fetch', fetcher);

    const wrapper = mount(App);
    await flushPromises();

    await wrapper.get('#campaign-id').setValue(CAMPAIGN_ID);
    await wrapper.get('#recovery-proof').setValue(HOST_PROOF_OLD);
    await wrapper.get('[data-testid="resume-campaign-form"]').trigger('submit');
    await flushPromises();

    expect(wrapper.text()).toContain('NIGHT-42');
    expect(wrapper.find('[data-testid="recovery-proof-card"]').exists()).toBe(true);
    expect(wrapper.text()).toContain('房间已恢复，但读取游戏状态失败');
    expect(realtimeMocks.start).toHaveBeenCalledWith('host-fresh-token');
  });

  it('handles blocked sessionStorage on mount and network errors during resume gracefully', async () => {
    const getItemSpy = vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new DOMException('Blocked', 'SecurityError');
    });
    const fetcher = vi.fn().mockRejectedValueOnce(new TypeError('Failed to fetch'));
    vi.stubGlobal('fetch', fetcher);

    const wrapper = mount(App);
    await flushPromises();
    getItemSpy.mockRestore();

    await wrapper.get('#campaign-id').setValue(CAMPAIGN_ID);
    await wrapper.get('#recovery-proof').setValue(HOST_PROOF_OLD);
    await wrapper.get('[data-testid="resume-campaign-form"]').trigger('submit');
    await flushPromises();

    expect(wrapper.get('[data-testid="home-error-banner"]').text()).toContain('网络连接失败，未能确认恢复结果');
    expect(wrapper.text()).not.toContain(HOST_PROOF_OLD);
  });

  it('surfaces expired-session recovery guidance on reload and cleans up recovery proof on room close', async () => {
    savePlayerSession({ roomId: ROOM_ID, playerId: PLAYER_ID, playerSessionToken: 'expired-token' });
    const fetcher = vi.fn()
      .mockResolvedValueOnce(Response.json({ code: 'room_not_found' }, { status: 404 }))
      .mockImplementation((input: RequestInfo | URL) => {
        const url = String(input);
        if (url.endsWith('/resume')) {
          return Promise.resolve(Response.json({
            playerId: PLAYER_ID,
            playerSessionToken: 'player-new-token',
            room: makeRoom(),
            recoveryProof: PLAYER_PROOF_NEW,
          }));
        }
        if (url.endsWith('/game')) return Promise.resolve(Response.json(makeGameSnapshot()));
        if (url.endsWith('/narrative')) {
          return Promise.resolve(Response.json({
            roomId: ROOM_ID,
            gameRevision: 7,
            entries: [],
            batch: { state: 'idle', baseRevision: 7, declarationCount: 0, hasSubmitted: false, canSubmit: false, canGenerate: false },
          }));
        }
        return Promise.resolve(Response.json({}));
      });
    vi.stubGlobal('fetch', fetcher);

    const wrapper = mount(App);
    await flushPromises();

    expect(sessionStorage.getItem(playerSessionStorageKey)).toBeNull();
    expect(wrapper.get('[data-testid="home-error-banner"]').text()).toContain('保存的会话已失效');
    expect(wrapper.get('[data-testid="home-error-banner"]').text()).toContain('个人恢复凭证恢复战役');

    await wrapper.get('#campaign-id').setValue(CAMPAIGN_ID);
    await wrapper.get('#recovery-proof').setValue(PLAYER_PROOF_OLD);
    await wrapper.get('[data-testid="resume-campaign-form"]').trigger('submit');
    await flushPromises();
    expect(wrapper.find('[data-testid="recovery-proof-card"]').exists()).toBe(true);

    realtimeMocks.callbacks?.onRoomClosed();
    await flushPromises();

    expect(wrapper.find('[data-testid="recovery-proof-card"]').exists()).toBe(false);
    expect(sessionStorage.getItem(playerSessionStorageKey)).toBeNull();
    expect(wrapper.get('[data-testid="home-status-banner"]').text()).toBe('房间已由房主关闭。');
    expect(wrapper.html()).not.toContain(PLAYER_PROOF_NEW);
  });

  it('never logs recovery proofs or writes them to browser storage in production client code', () => {
    const source = readClientProductionSource(resolve(process.cwd(), 'src'));
    expect(source).not.toMatch(/console\.\w+\([^)]*recoveryProof/i);
    expect(source).not.toMatch(/(?:localStorage|sessionStorage)\.setItem\([^)]*recoveryProof/i);
  });
});

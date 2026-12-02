import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import type { AiNarrativeEntrySnapshot, NarrativeBatchSnapshot, NarrativeViewSnapshot } from '../contracts/narrative';
import type { GameSnapshot, RoomSnapshot } from '../contracts/rooms';
import { ApiRequestError } from '../api/client';
import { RoomsApi } from '../api/rooms';
import LobbyView from './LobbyView.vue';

function makeRoom(overrides: Partial<RoomSnapshot> = {}): RoomSnapshot {
  return {
    roomId: 'room-1',
    inviteCode: 'NIGHT-42',
    hostPlayerId: 'host',
    maxPlayers: 2,
    status: 'Open',
    revision: 1,
    players: [
      { playerId: 'host', nickname: 'Host', isHost: true, isReady: true, isConnected: true },
      { playerId: 'member', nickname: 'Member', isHost: false, isReady: true, isConnected: true },
    ],
    aiConfiguration: null,
    ...overrides,
  };
}

function makeGameSnapshot(overrides: Partial<GameSnapshot> = {}): GameSnapshot {
  return {
    roomId: 'room-1',
    revision: 3,
    status: 'Active',
    createdAt: '2026-12-02T00:00:00Z',
    characters: [
      {
        characterId: 'host-char',
        ownerPlayerId: 'host',
        name: 'Host Investigator',
        checkValues: { spotHidden: 60 },
        health: { currentHp: 12, maxHp: 12, majorWound: false, unconscious: false, dying: false, dead: false, stabilized: false },
      },
      {
        characterId: 'member-char',
        ownerPlayerId: 'member',
        name: 'Member Investigator',
        checkValues: { spotHidden: 55 },
        health: { currentHp: 11, maxHp: 12, majorWound: false, unconscious: false, dying: false, dead: false, stabilized: false },
      },
    ],
    lastCheck: null,
    combat: null,
    investigation: null,
    ...overrides,
  };
}

function makeEntry(sequence: number, overrides: Partial<AiNarrativeEntrySnapshot> = {}): AiNarrativeEntrySnapshot {
  return {
    sequence,
    requestId: `550e8400-e29b-41d4-a716-${String(sequence).padStart(12, '0')}`,
    baseRevision: 3,
    narrative: `Keeper narration entry #${sequence}`,
    ...overrides,
  };
}

function makeNarrativeView(
  overrides: Partial<Omit<NarrativeViewSnapshot, 'batch'>> & { batch?: Partial<NarrativeBatchSnapshot> } = {},
): NarrativeViewSnapshot {
  const roomId = overrides.roomId ?? 'room-1';
  const gameRevision = overrides.gameRevision ?? 3;
  return {
    roomId,
    gameRevision,
    history: overrides.history ?? {
      roomId,
      sequence: 0,
      entries: [],
    },
    batch: {
      state: 'idle',
      baseRevision: 0,
      declarationCount: 0,
      hasSubmitted: false,
      canSubmit: true,
      canGenerate: false,
      ...overrides.batch,
    },
  };
}

function makeNarrativeApi(overrides: Partial<Record<keyof RoomsApi, ReturnType<typeof vi.fn>>> = {}): RoomsApi {
  return {
    getCombatEncounters: vi.fn().mockResolvedValue([]),
    getGame: vi.fn(),
    getNarrative: vi.fn().mockResolvedValue(makeNarrativeView()),
    declareNarrativeAction: vi.fn(),
    generateNarrative: vi.fn(),
    ...overrides,
  } as unknown as RoomsApi;
}

describe('LobbyView Phase 3H narrative integration', () => {
  it('explains disabled host generation and clarifies what public actions expose', async () => {
    const api = makeNarrativeApi();
    const wrapper = mount(LobbyView, {
      props: {
        room: makeRoom(),
        gameSnapshot: makeGameSnapshot(),
        currentPlayerId: 'host',
        busy: false,
        errorMessage: '',
        connectionStatus: 'connected',
        api,
        token: 'host-token',
      },
    });
    await flushPromises();
    expect(wrapper.get('[data-testid="narrative-generate-hint"]').text()).toContain('Set an API key');
    expect(wrapper.get('[data-testid="narrative-generate-button"]').attributes('disabled')).toBeDefined();
    expect(wrapper.text()).toContain('not a list of raw actions');
    await wrapper.setProps({
      room: makeRoom({
        revision: 2,
        aiConfiguration: { provider: 'deepseek', endpoint: 'https://api.deepseek.com/v1/chat/completions', model: 'deepseek-chat', credentialPresent: true },
      }),
    });
    await flushPromises();
    expect(wrapper.get('[data-testid="narrative-generate-hint"]').text()).toContain('Wait for at least one public action');
    expect(wrapper.get('[data-testid="narrative-generate-button"]').attributes('disabled')).toBeDefined();
    wrapper.unmount();
  });

  it('does not fetch or render narrative workspace before the game is initialized', async () => {
    const api = makeNarrativeApi();
    const wrapper = mount(LobbyView, {
      props: {
        room: makeRoom(),
        gameSnapshot: null,
        currentPlayerId: 'member',
        busy: false,
        errorMessage: '',
        connectionStatus: 'connected',
        api,
        token: 'member-token',
      },
    });
    await flushPromises();

    expect(api.getNarrative).not.toHaveBeenCalled();
    expect(wrapper.find('[data-testid="narrative-workspace"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="ai-narrative-panel"]').exists()).toBe(false);
  });

  it('loads authorized narrative view, renders escaped history via AiNarrativePanel, and enforces server canSubmit/canGenerate authority', async () => {
    const xssNarrative = '<script>window.__xss=true</script><img src="x" onerror="alert(1)" />\nFog curls around the lantern & <b>pier</b>.';
    const uuid = '550e8400-e29b-41d4-a716-446655440099';
    const memberApi = makeNarrativeApi({
      getNarrative: vi.fn().mockResolvedValue(makeNarrativeView({
        history: {
          roomId: 'room-1',
          sequence: 1,
          entries: [makeEntry(1, { requestId: uuid, narrative: xssNarrative })],
        },
        batch: {
          state: 'collecting',
          baseRevision: 3,
          declarationCount: 1,
          hasSubmitted: false,
          canSubmit: false,
          canGenerate: true,
        },
      })),
    });

    const memberWrapper = mount(LobbyView, {
      props: {
        room: makeRoom(),
        gameSnapshot: makeGameSnapshot(),
        currentPlayerId: 'member',
        busy: false,
        errorMessage: '',
        connectionStatus: 'connected',
        api: memberApi,
        token: 'member-token',
      },
    });
    await flushPromises();

    expect(memberApi.getNarrative).toHaveBeenCalledWith('room-1', 'member-token');
    expect(memberWrapper.get('[data-testid="ai-narrative-entry-text"]').text()).toBe(xssNarrative);
    expect(memberWrapper.findAll('script')).toHaveLength(0);
    expect(memberWrapper.findAll('img')).toHaveLength(0);
    expect(memberWrapper.findAll('b')).toHaveLength(0);
    expect(memberWrapper.text()).not.toContain(uuid);
    expect(memberWrapper.html()).not.toContain(uuid);

    // Server canSubmit: false disables action input and submit even when hasSubmitted is false.
    expect(memberWrapper.get('[data-testid="narrative-action-input"]').attributes('disabled')).toBeDefined();
    expect(memberWrapper.get('[data-testid="narrative-declare-submit"]').attributes('disabled')).toBeDefined();
    // Non-host never sees Generate button even if a malformed payload set canGenerate: true.
    expect(memberWrapper.find('[data-testid="narrative-generate-button"]').exists()).toBe(false);

    // Host sees Generate button, strictly obeying server canGenerate.
    const hostApi = makeNarrativeApi({
      getNarrative: vi.fn().mockResolvedValue(makeNarrativeView({
        batch: {
          state: 'collecting',
          baseRevision: 3,
          declarationCount: 2,
          hasSubmitted: true,
          canSubmit: false,
          canGenerate: false,
        },
      })),
    });
    const hostWrapper = mount(LobbyView, {
      props: {
        room: makeRoom(),
        gameSnapshot: makeGameSnapshot(),
        currentPlayerId: 'host',
        busy: false,
        errorMessage: '',
        connectionStatus: 'connected',
        api: hostApi,
        token: 'host-token',
      },
    });
    await flushPromises();

    expect(hostWrapper.get('[data-testid="narrative-generate-button"]').attributes('disabled')).toBeDefined();
    await hostWrapper.get('[data-testid="narrative-generate-button"]').trigger('click');
    expect(hostApi.generateNarrative).not.toHaveBeenCalled();

    // Non-owner observer without own character cannot submit public action even if canSubmit is true.
    const observerApi = makeNarrativeApi({
      getNarrative: vi.fn().mockResolvedValue(makeNarrativeView({
        batch: { canSubmit: true },
      })),
    });
    const observerWrapper = mount(LobbyView, {
      props: {
        room: makeRoom({
          players: [
            { playerId: 'host', nickname: 'Host', isHost: true, isReady: true, isConnected: true },
            { playerId: 'observer', nickname: 'Observer', isHost: false, isReady: true, isConnected: true },
          ],
        }),
        gameSnapshot: makeGameSnapshot(),
        currentPlayerId: 'observer',
        busy: false,
        errorMessage: '',
        connectionStatus: 'connected',
        api: observerApi,
        token: 'observer-token',
      },
    });
    await flushPromises();

    expect(observerWrapper.find('[data-testid="narrative-declare-form"]').exists()).toBe(false);
    expect(observerWrapper.get('[data-testid="narrative-no-character"]').text()).toContain('Only players controlling an investigator character');
  });

  it('enforces 1024 UTF-8 bytes via TextEncoder, submits exact declare fields without auto-generating, and prevents duplicate in-flight mutations', async () => {
    let resolveDeclare: (view: NarrativeViewSnapshot) => void = () => undefined;
    const afterDeclareView = makeNarrativeView({
      batch: {
        state: 'collecting',
        baseRevision: 3,
        declarationCount: 1,
        hasSubmitted: true,
        canSubmit: false,
        canGenerate: true,
      },
    });
    let resolveGenerate: (view: NarrativeViewSnapshot) => void = () => undefined;
    const afterGenerateView = makeNarrativeView({
      history: {
        roomId: 'room-1',
        sequence: 1,
        entries: [makeEntry(1, { narrative: 'The floorboards creak beneath your boots.' })],
      },
      batch: {
        state: 'idle',
        baseRevision: 0,
        declarationCount: 0,
        hasSubmitted: false,
        canSubmit: true,
        canGenerate: false,
      },
    });

    const api = makeNarrativeApi({
      getNarrative: vi.fn().mockResolvedValue(makeNarrativeView({
        batch: {
          state: 'idle',
          baseRevision: 0,
          declarationCount: 0,
          hasSubmitted: false,
          canSubmit: true,
          canGenerate: false,
        },
      })),
      declareNarrativeAction: vi.fn().mockImplementation(
        () => new Promise<NarrativeViewSnapshot>((resolve) => { resolveDeclare = resolve; }),
      ),
      generateNarrative: vi.fn().mockImplementation(
        () => new Promise<NarrativeViewSnapshot>((resolve) => { resolveGenerate = resolve; }),
      ),
    });

    const wrapper = mount(LobbyView, {
      props: {
        room: makeRoom(),
        gameSnapshot: makeGameSnapshot(),
        currentPlayerId: 'host',
        busy: false,
        errorMessage: '',
        connectionStatus: 'connected',
        api,
        token: 'host-token',
      },
    });
    await flushPromises();

    // 342 CJK chars => 342 UTF-16 code units, 1026 UTF-8 bytes (> 1024) must be blocked client-side.
    const overLimitText = '查'.repeat(342);
    await wrapper.get('[data-testid="narrative-action-input"]').setValue(overLimitText);
    expect(wrapper.get('[data-testid="narrative-action-bytes"]').text()).toContain('1026 / 1024 UTF-8 bytes');
    expect(wrapper.find('[data-testid="narrative-action-limit-error"]').exists()).toBe(true);
    expect(wrapper.get('[data-testid="narrative-declare-submit"]').attributes('disabled')).toBeDefined();
    await wrapper.get('[data-testid="narrative-declare-form"]').trigger('submit');
    expect(api.declareNarrativeAction).not.toHaveBeenCalled();

    // Exact 1024 UTF-8 bytes (341 CJK chars * 3 + 1 ASCII byte = 1024) is accepted.
    const exactLimitText = `${'查'.repeat(341)}a`;
    await wrapper.get('[data-testid="narrative-action-input"]').setValue(exactLimitText);
    expect(wrapper.get('[data-testid="narrative-action-bytes"]').text()).toContain('1024 / 1024 UTF-8 bytes');
    expect(wrapper.get('[data-testid="narrative-declare-submit"]').attributes('disabled')).toBeUndefined();

    // Submit twice while in flight: busy disables duplicate submission.
    await wrapper.get('[data-testid="narrative-declare-form"]').trigger('submit');
    await wrapper.get('[data-testid="narrative-declare-form"]').trigger('submit');
    expect(api.declareNarrativeAction).toHaveBeenCalledTimes(1);
    expect(api.declareNarrativeAction).toHaveBeenCalledWith('room-1', 'host-token', {
      expectedGameRevision: 3,
      characterId: 'host-char',
      actionText: exactLimitText,
    });
    expect(api.generateNarrative).not.toHaveBeenCalled();

    resolveDeclare(afterDeclareView);
    await flushPromises();

    // POST success applies authorized view directly without extra GET or auto-generate.
    expect(api.getNarrative).toHaveBeenCalledTimes(1);
    expect(api.generateNarrative).not.toHaveBeenCalled();
    expect(wrapper.get('[data-testid="narrative-batch-count"]').text()).toContain('1 submitted');
    expect(wrapper.find('[data-testid="narrative-batch-submitted"]').exists()).toBe(true);
    expect((wrapper.get('[data-testid="narrative-action-input"]').element as HTMLTextAreaElement).value).toBe('');

    // Explicit host generate: double-click while in flight triggers only 1 POST.
    expect(wrapper.get('[data-testid="narrative-generate-button"]').attributes('disabled')).toBeUndefined();
    await wrapper.get('[data-testid="narrative-generate-button"]').trigger('click');
    await wrapper.get('[data-testid="narrative-generate-button"]').trigger('click');
    expect(api.generateNarrative).toHaveBeenCalledTimes(1);
    expect(api.generateNarrative).toHaveBeenCalledWith('room-1', 'host-token', {
      expectedGameRevision: 3,
    });
    expect(wrapper.find('[data-testid="ai-narrative-pending"]').exists()).toBe(true);

    resolveGenerate(afterGenerateView);
    await flushPromises();

    expect(api.getNarrative).toHaveBeenCalledTimes(1);
    expect(wrapper.get('[data-testid="ai-narrative-sequence"]').text()).toContain('SEQ 1');
    expect(wrapper.get('[data-testid="ai-narrative-entry-text"]').text()).toBe('The floorboards creak beneath your boots.');
  });

  it('refreshes narrative once and game snapshot when needed on stale revision without auto-retrying POST', async () => {
    const staleRefreshedNarrative = makeNarrativeView({
      gameRevision: 4,
      batch: { state: 'idle', canSubmit: true, canGenerate: false },
    });
    const staleRefreshedGame = makeGameSnapshot({ revision: 4 });

    const api = makeNarrativeApi({
      getNarrative: vi.fn()
        .mockResolvedValueOnce(makeNarrativeView({ gameRevision: 3, batch: { canSubmit: true } }))
        .mockResolvedValueOnce(staleRefreshedNarrative),
      declareNarrativeAction: vi.fn().mockRejectedValueOnce(
        new ApiRequestError(409, 'Room unavailable', 'narrative_stale_revision', 4),
      ),
      getGame: vi.fn().mockResolvedValueOnce(staleRefreshedGame),
    });

    const wrapper = mount(LobbyView, {
      props: {
        room: makeRoom(),
        gameSnapshot: makeGameSnapshot({ revision: 3 }),
        currentPlayerId: 'member',
        busy: false,
        errorMessage: '',
        connectionStatus: 'connected',
        api,
        token: 'member-token',
      },
    });
    await flushPromises();

    await wrapper.get('[data-testid="narrative-action-input"]').setValue('Inspect the dock manifest.');
    await wrapper.get('[data-testid="narrative-declare-form"]').trigger('submit');
    await flushPromises();

    expect(api.declareNarrativeAction).toHaveBeenCalledTimes(1);
    expect(api.getNarrative).toHaveBeenCalledTimes(2);
    expect(api.getGame).toHaveBeenCalledTimes(1);
    expect(api.getGame).toHaveBeenCalledWith('room-1', 'member-token');
    expect(wrapper.emitted('gameSnapshot')?.[0]).toEqual([staleRefreshedGame]);
    expect(wrapper.get('[data-testid="ai-narrative-status"]').text()).toContain('Narration was skipped because the room state changed.');
    expect(wrapper.get('[data-testid="narrative-error"]').text()).toContain('Game state changed');

    // When parent applies the refreshed gameSnapshot at the exact recovered revision, no redundant third GET fires.
    await wrapper.setProps({ gameSnapshot: staleRefreshedGame });
    await flushPromises();
    expect(api.getNarrative).toHaveBeenCalledTimes(2);
  });

  it('skips game snapshot GET on stale revision when gameSnapshot already matches currentGameRevision', async () => {
    const api = makeNarrativeApi({
      getNarrative: vi.fn()
        .mockResolvedValueOnce(makeNarrativeView({ gameRevision: 3, batch: { canSubmit: true } }))
        .mockResolvedValueOnce(makeNarrativeView({ gameRevision: 3, batch: { state: 'collecting', baseRevision: 3, declarationCount: 1, canSubmit: false, canGenerate: false } })),
      declareNarrativeAction: vi.fn().mockRejectedValueOnce(
        new ApiRequestError(409, 'Room unavailable', 'narrative_stale_revision', 3),
      ),
      getGame: vi.fn(),
    });

    const wrapper = mount(LobbyView, {
      props: {
        room: makeRoom(),
        gameSnapshot: makeGameSnapshot({ revision: 3 }),
        currentPlayerId: 'member',
        busy: false,
        errorMessage: '',
        connectionStatus: 'connected',
        api,
        token: 'member-token',
      },
    });
    await flushPromises();

    await wrapper.get('[data-testid="narrative-action-input"]').setValue('Inspect the harbor bell.');
    await wrapper.get('[data-testid="narrative-declare-form"]').trigger('submit');
    await flushPromises();

    expect(api.declareNarrativeAction).toHaveBeenCalledTimes(1);
    expect(api.getNarrative).toHaveBeenCalledTimes(2);
    expect(api.getGame).not.toHaveBeenCalled();
  });

  it.each([
    ['transport failure', new ApiRequestError(0, 'Network error'), 'Narration request could not be confirmed; refreshed the current narrative state.', 'Narration could not be completed. Try again later.'],
    ['503 unavailable', new ApiRequestError(503, 'Server unavailable', 'narrative_unavailable'), '', 'AI Keeper narration is currently unavailable.'],
    ['502 rejected', new ApiRequestError(502, 'Server unavailable', 'narrative_rejected'), '', 'Narration could not be displayed because the response was rejected.'],
    ['500 failed', new ApiRequestError(500, 'Server unavailable', 'narrative_failed'), '', 'Narration could not be completed. Try again later.'],
  ] as const)('refreshes narrative once on %s during generate without auto-retrying or echoing raw text', async (_label, failure, expectedBanner, expectedPanelStatus) => {
    const api = makeNarrativeApi({
      getNarrative: vi.fn()
        .mockResolvedValueOnce(makeNarrativeView({ batch: { state: 'collecting', baseRevision: 3, declarationCount: 1, canSubmit: false, canGenerate: true } }))
        .mockResolvedValueOnce(makeNarrativeView({ batch: { state: 'collecting', baseRevision: 3, declarationCount: 1, canSubmit: false, canGenerate: true } })),
      generateNarrative: vi.fn().mockRejectedValueOnce(failure),
    });

    const wrapper = mount(LobbyView, {
      props: {
        room: makeRoom(),
        gameSnapshot: makeGameSnapshot(),
        currentPlayerId: 'host',
        busy: false,
        errorMessage: '',
        connectionStatus: 'connected',
        api,
        token: 'host-token',
      },
    });
    await flushPromises();

    await wrapper.get('[data-testid="narrative-generate-button"]').trigger('click');
    await flushPromises();

    expect(api.generateNarrative).toHaveBeenCalledTimes(1);
    expect(api.getNarrative).toHaveBeenCalledTimes(2);
    expect(api.getGame).not.toHaveBeenCalled();
    expect(wrapper.get('[data-testid="ai-narrative-status"]').text()).toBe(expectedPanelStatus);
    if (expectedBanner) {
      expect(wrapper.get('[data-testid="narrative-error"]').text()).toBe(expectedBanner);
    }
  });

  it.each([
    [400, 'narrative_invalid_intent', 'Public action was rejected as invalid. Check your text and try again.'],
    [403, 'narrative_not_eligible', 'You are not currently eligible for this narration action.'],
    [409, 'narrative_already_submitted', 'Your character has already submitted an action for the current batch.'],
    [409, 'narrative_busy', 'A narration request is already in progress.'],
  ] as const)('maps safe non-5xx narrative code %s %s without auto-retry or raw leak', async (status, code, expectedMessage) => {
    const api = makeNarrativeApi({
      getNarrative: vi.fn().mockResolvedValue(makeNarrativeView({ batch: { canSubmit: true } })),
      declareNarrativeAction: vi.fn().mockRejectedValueOnce(new ApiRequestError(status, 'Room unavailable', code)),
    });

    const wrapper = mount(LobbyView, {
      props: {
        room: makeRoom(),
        gameSnapshot: makeGameSnapshot(),
        currentPlayerId: 'member',
        busy: false,
        errorMessage: '',
        connectionStatus: 'connected',
        api,
        token: 'member-token',
      },
    });
    await flushPromises();

    await wrapper.get('[data-testid="narrative-action-input"]').setValue('Check the corridor door.');
    await wrapper.get('[data-testid="narrative-declare-form"]').trigger('submit');
    await flushPromises();

    expect(api.declareNarrativeAction).toHaveBeenCalledTimes(1);
    expect(api.getNarrative).toHaveBeenCalledTimes(1);
    expect(wrapper.get('[data-testid="narrative-error"]').text()).toBe(expectedMessage);
  });

  it('refreshes on game revision, room revision, reconnect, token change, and SignalR narrativeRefreshKey while coalescing concurrent triggers', async () => {
    const pendingResolvers: Array<(view: NarrativeViewSnapshot) => void> = [];
    const getNarrative = vi.fn().mockImplementation(
      () => new Promise<NarrativeViewSnapshot>((resolve) => { pendingResolvers.push(resolve); }),
    );
    const api = makeNarrativeApi({ getNarrative });

    const wrapper = mount(LobbyView, {
      props: {
        room: makeRoom({ revision: 1 }),
        gameSnapshot: makeGameSnapshot({ revision: 3 }),
        currentPlayerId: 'member',
        busy: false,
        errorMessage: '',
        connectionStatus: 'connected',
        api,
        token: 'token-1',
        narrativeRefreshKey: 0,
      },
    });

    // Initial GET in flight; fire multiple rapid invalidations before it resolves.
    expect(getNarrative).toHaveBeenCalledTimes(1);
    await wrapper.setProps({ narrativeRefreshKey: 1 });
    await wrapper.setProps({ narrativeRefreshKey: 2 });
    await wrapper.setProps({ room: makeRoom({ revision: 2 }) });
    await wrapper.setProps({ gameSnapshot: makeGameSnapshot({ revision: 4 }) });

    // Coalesced: still only 1 GET in flight until the first resolves.
    expect(getNarrative).toHaveBeenCalledTimes(1);

    pendingResolvers[0](makeNarrativeView({ gameRevision: 3 }));
    await flushPromises();

    // Exactly one coalesced follow-up GET starts after the first settles.
    expect(getNarrative).toHaveBeenCalledTimes(2);
    pendingResolvers[1](makeNarrativeView({ gameRevision: 4 }));
    await flushPromises();

    // Disconnecting does not trigger a doomed GET; reconnecting to connected triggers a refresh.
    await wrapper.setProps({ connectionStatus: 'reconnecting' });
    await flushPromises();
    expect(getNarrative).toHaveBeenCalledTimes(2);

    await wrapper.setProps({ connectionStatus: 'connected' });
    expect(getNarrative).toHaveBeenCalledTimes(3);
    pendingResolvers[2](makeNarrativeView({ gameRevision: 4 }));
    await flushPromises();

    // Token rotation clears state and refreshes with the new token.
    await wrapper.setProps({ token: 'token-2' });
    expect(getNarrative).toHaveBeenCalledTimes(4);
    expect(getNarrative).toHaveBeenLastCalledWith('room-1', 'token-2');
    pendingResolvers[3](makeNarrativeView({ gameRevision: 4 }));
    await flushPromises();
  });

  it('guards against wrong-room/stale-generation responses, rejects equal conflicting history, and clears on room switch and unmount', async () => {
    let resolveRoom1Delayed: (view: NarrativeViewSnapshot) => void = () => undefined;
    const room1Initial = makeNarrativeView({
      roomId: 'room-1',
      gameRevision: 4,
      history: {
        roomId: 'room-1',
        sequence: 1,
        entries: [makeEntry(1, { narrative: 'Room 1 original narration.' })],
      },
      batch: { state: 'idle', canSubmit: true, canGenerate: false },
    });
    const room1Conflicting = makeNarrativeView({
      roomId: 'room-1',
      gameRevision: 4,
      history: {
        roomId: 'room-1',
        sequence: 1,
        entries: [makeEntry(1, { narrative: 'Conflicting rewritten narration.' })],
      },
      batch: { state: 'collecting', baseRevision: 4, declarationCount: 1, canSubmit: false, canGenerate: true },
    });
    const room1BatchUpdate = makeNarrativeView({
      roomId: 'room-1',
      gameRevision: 4,
      history: {
        roomId: 'room-1',
        sequence: 1,
        entries: [makeEntry(1, { narrative: 'Room 1 original narration.' })],
      },
      batch: { state: 'collecting', baseRevision: 4, declarationCount: 1, hasSubmitted: true, canSubmit: false, canGenerate: true },
    });
    const room2View = makeNarrativeView({
      roomId: 'room-2',
      gameRevision: 1,
      history: {
        roomId: 'room-2',
        sequence: 1,
        entries: [makeEntry(1, { narrative: 'Room 2 fresh narration.' })],
      },
      batch: { state: 'idle', canSubmit: true, canGenerate: false },
    });

    const getNarrative = vi.fn()
      .mockResolvedValueOnce(room1Initial)
      .mockResolvedValueOnce(room1Conflicting)
      .mockResolvedValueOnce(room1BatchUpdate)
      .mockImplementationOnce(() => new Promise<NarrativeViewSnapshot>((resolve) => { resolveRoom1Delayed = resolve; }))
      .mockResolvedValueOnce(room2View);
    const api = makeNarrativeApi({ getNarrative });

    const wrapper = mount(LobbyView, {
      props: {
        room: makeRoom({ roomId: 'room-1' }),
        gameSnapshot: makeGameSnapshot({ roomId: 'room-1', revision: 4 }),
        currentPlayerId: 'member',
        busy: false,
        errorMessage: '',
        connectionStatus: 'connected',
        api,
        token: 'token-1',
        narrativeRefreshKey: 0,
      },
    });
    await flushPromises();
    expect(wrapper.get('[data-testid="ai-narrative-entry-text"]').text()).toBe('Room 1 original narration.');

    // Equal-sequence conflicting history is rejected.
    await wrapper.setProps({ narrativeRefreshKey: 1 });
    await flushPromises();
    expect(wrapper.get('[data-testid="ai-narrative-entry-text"]').text()).toBe('Room 1 original narration.');
    expect(wrapper.get('[data-testid="narrative-batch-count"]').text()).toContain('0 submitted');

    // Same-sequence non-conflicting batch update is accepted.
    await wrapper.setProps({ narrativeRefreshKey: 2 });
    await flushPromises();
    expect(wrapper.get('[data-testid="narrative-batch-count"]').text()).toContain('1 submitted');

    // Start a delayed room-1 refresh, then switch rooms to room-2.
    await wrapper.setProps({ narrativeRefreshKey: 3 });
    await wrapper.setProps({
      room: makeRoom({ roomId: 'room-2', inviteCode: 'DAWN-99' }),
      gameSnapshot: makeGameSnapshot({ roomId: 'room-2', revision: 1 }),
      token: 'token-2',
      narrativeRefreshKey: 0,
    });
    await flushPromises();

    // Room-2 narrative is shown; late room-1 response is dropped.
    expect(wrapper.get('[data-testid="ai-narrative-entry-text"]').text()).toBe('Room 2 fresh narration.');
    resolveRoom1Delayed(makeNarrativeView({
      roomId: 'room-1',
      gameRevision: 99,
      history: {
        roomId: 'room-1',
        sequence: 9,
        entries: [makeEntry(9, { narrative: 'Late room-1 narration that must never leak.' })],
      },
    }));
    await flushPromises();
    expect(wrapper.get('[data-testid="ai-narrative-entry-text"]').text()).toBe('Room 2 fresh narration.');
    expect(wrapper.text()).not.toContain('Late room-1 narration');

    // Switching to an uninitialized room clears narrative state without fetching.
    const callsBeforeSwitchToUninitialized = getNarrative.mock.calls.length;
    await wrapper.setProps({
      room: makeRoom({ roomId: 'room-3', inviteCode: 'DUSK-00' }),
      gameSnapshot: null,
      token: 'token-3',
      narrativeRefreshKey: 0,
    });
    await flushPromises();
    expect(getNarrative).toHaveBeenCalledTimes(callsBeforeSwitchToUninitialized);
    expect(wrapper.find('[data-testid="narrative-workspace"]').exists()).toBe(false);
    expect(wrapper.text()).not.toContain('Room 2 fresh narration.');

    // Switching back to an initialized room and unmounting ignores any late resolution.
    let resolveAfterUnmount: (view: NarrativeViewSnapshot) => void = () => undefined;
    getNarrative.mockImplementationOnce(
      () => new Promise<NarrativeViewSnapshot>((resolve) => { resolveAfterUnmount = resolve; }),
    );
    await wrapper.setProps({
      room: makeRoom({ roomId: 'room-2', inviteCode: 'DAWN-99' }),
      gameSnapshot: makeGameSnapshot({ roomId: 'room-2', revision: 1 }),
      token: 'token-2',
      narrativeRefreshKey: 1,
    });
    wrapper.unmount();
    expect(() => resolveAfterUnmount(room2View)).not.toThrow();
    await flushPromises();
  });

  it('creates no duplicate SignalR hub, uses no raw HTML directives, and schedules no auto-retry timers', async () => {
    const setTimeoutSpy = vi.spyOn(globalThis, 'setTimeout');
    const setIntervalSpy = vi.spyOn(globalThis, 'setInterval');
    try {
      const api = makeNarrativeApi({
        getNarrative: vi.fn().mockRejectedValueOnce(new ApiRequestError(503, 'Server unavailable', 'narrative_unavailable')),
      });
      const wrapper = mount(LobbyView, {
        props: {
          room: makeRoom(),
          gameSnapshot: makeGameSnapshot(),
          currentPlayerId: 'member',
          busy: false,
          errorMessage: '',
          connectionStatus: 'connected',
          api,
          token: 'member-token',
        },
      });
      await flushPromises();
      expect(setTimeoutSpy).not.toHaveBeenCalled();
      expect(setIntervalSpy).not.toHaveBeenCalled();
      wrapper.unmount();
    } finally {
      setTimeoutSpy.mockRestore();
      setIntervalSpy.mockRestore();
    }

    const lobbySource = readFileSync(resolve(process.cwd(), 'src/components/LobbyView.vue'), 'utf8');
    expect(lobbySource).not.toContain('HubConnectionBuilder');
    expect(lobbySource).not.toContain('createRoomConnection');
    expect(lobbySource).not.toContain('v-html');
    expect(lobbySource).not.toContain('innerHTML');
    expect(lobbySource).not.toContain('setTimeout');
    expect(lobbySource).not.toContain('setInterval');
  });
});

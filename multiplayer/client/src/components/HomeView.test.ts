import { describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { readFileSync, readdirSync } from 'node:fs';
import { resolve } from 'node:path';
import type { GameSnapshot } from '../contracts/rooms';
import HomeView from './HomeView.vue';
import LobbyView from './LobbyView.vue';

function readClientProductionSource(directory: string): string {
  return readdirSync(directory, { withFileTypes: true })
    .flatMap((entry) => {
      const path = resolve(directory, entry.name);
      if (entry.isDirectory()) return [readClientProductionSource(path)];
      if (!entry.name.endsWith('.ts') && !entry.name.endsWith('.vue')) return [];
      if (entry.name.endsWith('.test.ts')) return [];
      return [readFileSync(path, 'utf8')];
    })
    .join('\n');
}
import { RoomsApi } from '../api/rooms';
import { ApiRequestError } from '../api/client';

describe('lobby views', () => {
  it('validates create and join forms before emitting requests', async () => {
    const wrapper = mount(HomeView, { props: { busy: false, errorMessage: '' } });
    await wrapper.get('form').trigger('submit');
    expect(wrapper.text()).toContain('请输入昵称');
    expect(wrapper.emitted('create')).toBeUndefined();

    await wrapper.get('#create-nickname').setValue('Host');
    await wrapper.get('form').trigger('submit');
    expect(wrapper.emitted('create')?.[0]).toEqual([{ nickname: 'Host', maxPlayers: 4 }]);
  });

  it('sends only the campaign id and masked proof, then clears the input', async () => {
    const wrapper = mount(HomeView, { props: { busy: false, errorMessage: '' } });
    const input = wrapper.get<HTMLInputElement>('#recovery-proof');
    const form = wrapper.findAll('form')[2];
    await form.trigger('submit');
    expect(wrapper.get('[role=alert]').text()).toContain('请输入有效的战役编号和个人恢复凭证');
    expect(wrapper.emitted('resume')).toBeUndefined();

    const campaignId = '15431224-9c8e-47a2-9ebb-447e4412fd08';
    const recoveryProof = ['a'.repeat(32), 'b'.repeat(32), 'c'.repeat(64)].join('.');
    expect(input.attributes('type')).toBe('password');
    await wrapper.get('#campaign-id').setValue(campaignId);
    await input.setValue(recoveryProof);
    await form.trigger('submit');
    expect(wrapper.emitted('resume')).toEqual([[{ campaignId, recoveryProof }]]);
    expect(input.element.value).toBe('');
  });

  it('renders server snapshot players and distinguishes host controls', () => {
    const wrapper = mount(LobbyView, {
      props: {
      currentPlayerId: 'player-1',
        gameSnapshot: null,
        busy: false,
        errorMessage: '',
        connectionStatus: 'connected',
        api: {} as RoomsApi,
        token: 'session-token',
        room: {
          roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'player-1', maxPlayers: 4,
          status: 'Open', revision: 3,
          players: [{ playerId: 'player-1', nickname: 'Host', isHost: true, isReady: false, isConnected: true }],
          aiConfiguration: null,
        },
      },
    });

    expect(wrapper.text()).toContain('NIGHT-42');
    expect(wrapper.text()).toContain('Host · 房主');
    expect(wrapper.text()).toContain('关闭房间');
  });

  it('does not render host AI controls for a member', () => {
    const wrapper = mount(LobbyView, {
      props: {
      currentPlayerId: 'player-2',
        gameSnapshot: null,
        busy: false,
        errorMessage: '',
        connectionStatus: 'connected',
        api: {} as RoomsApi,
        token: 'session-token',
        room: {
          roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'player-1', maxPlayers: 4,
          status: 'Lobby', revision: 3,
          players: [{ playerId: 'player-2', nickname: 'Member', isHost: false, isReady: false, isConnected: true }],
          aiConfiguration: null,
        },
      },
    });

    expect(wrapper.text()).not.toContain('AI 模型配置');
  });

  it('shows only the own check action and sends the minimal check intent', async () => {
    const resolveCheck = vi.fn().mockResolvedValue({
      snapshot: {
        roomId: 'room-1', revision: 2, status: 'Active', createdAt: '2026-08-17T00:00:00Z',
        characters: [
          { characterId: 'character-1', ownerPlayerId: 'player-1', name: 'Host Character', checkValues: { spotHidden: 60 }, health: { currentHp: 12, maxHp: 12, majorWound: false, unconscious: false, dying: false, dead: false, stabilized: false } },
          { characterId: 'character-2', ownerPlayerId: 'player-2', name: 'Member Character', checkValues: {}, health: null },
        ],
        lastCheck: { checkId: 'check-1', playerId: 'player-1', characterId: 'character-1', checkKey: 'spotHidden', target: 60, roll: 41, successLevel: 'regular', passed: true, gameRevision: 2, createdAt: '2026-08-17T00:00:00Z' },
      },
      check: { target: 60, roll: 41, successLevel: 'regular', passed: true },
    });
    const api = Object.assign({ resolveCheck }, {} as RoomsApi) as RoomsApi;
    const wrapper = mount(LobbyView, {
      props: {
        currentPlayerId: 'player-1', gameSnapshot: {
          roomId: 'room-1', revision: 1, status: 'Active', createdAt: '2026-08-17T00:00:00Z',
          characters: [
            { characterId: 'character-1', ownerPlayerId: 'player-1', name: 'Host Character', checkValues: { spotHidden: 60 }, health: { currentHp: 7, maxHp: 12, majorWound: true, unconscious: false, dying: false, dead: false, stabilized: false } },
            { characterId: 'character-2', ownerPlayerId: 'player-2', name: 'Member Character', checkValues: {}, health: null },
          ], lastCheck: null,
        },
        busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'session-token',
        room: {
          roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'player-1', maxPlayers: 2, status: 'Open', revision: 3,
          players: [
            { playerId: 'player-1', nickname: 'Host', isHost: true, isReady: false, isConnected: true },
            { playerId: 'player-2', nickname: 'Member', isHost: false, isReady: false, isConnected: true },
          ], aiConfiguration: null,
        },
      },
    });

    expect(wrapper.findAll('[data-testid="check-spotHidden"]')).toHaveLength(1);
    expect(wrapper.text()).toContain('其他玩家需在自己的界面执行检定。');
    await wrapper.get('[data-testid="check-spotHidden"]').trigger('click');
    await new Promise((resolve) => setTimeout(resolve, 0));

    expect(resolveCheck).toHaveBeenCalledWith('room-1', 'session-token', {
      characterId: 'character-1', checkKey: 'spotHidden',
    });
    const result = await resolveCheck.mock.results[0].value as { snapshot: GameSnapshot };
    await wrapper.setProps({ gameSnapshot: result.snapshot });
    expect(wrapper.get('[data-testid="last-check"]').text()).toContain('普通成功');
  });

  it('renders only server-projected health and never creates a damage control', () => {
    const wrapper = mount(LobbyView, {
      props: {
        currentPlayerId: 'player-1', busy: false, errorMessage: '', connectionStatus: 'connected', api: {} as RoomsApi, token: 'session-token',
        room: { roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'player-1', maxPlayers: 2, status: 'Open', revision: 1, players: [], aiConfiguration: null },
        gameSnapshot: {
          roomId: 'room-1', revision: 2, status: 'Active', createdAt: '2026-08-17T00:00:00Z', lastCheck: null,
          characters: [{ characterId: 'character-1', ownerPlayerId: 'player-1', name: 'Host Character', checkValues: { spotHidden: 60 }, health: { currentHp: 7, maxHp: 12, majorWound: true, unconscious: false, dying: false, dead: false, stabilized: false } }],
        },
      },
    });

    expect(wrapper.get('[data-testid="character-health"]').text()).toContain('生命值 7 / 12 · 重伤');
    expect(wrapper.findAll('button').map(button => button.text()).join(' ')).not.toMatch(/damage|heal|kill|伤害|治疗|击杀/i);
  });

  it('renders exact read-only stabilized, dying, dead, and unconscious labels from server snapshots', () => {
    const resolveCheck = vi.fn();
    const api = Object.assign({ resolveCheck }, {} as RoomsApi) as RoomsApi;
    const wrapper = mount(LobbyView, {
      props: {
        currentPlayerId: 'player-1', busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'session-token',
        room: { roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'player-1', maxPlayers: 2, status: 'Open', revision: 1, players: [], aiConfiguration: null },
        gameSnapshot: {
          roomId: 'room-1', revision: 3, status: 'Active', createdAt: '2026-08-17T00:00:00Z', lastCheck: null,
          characters: [
            { characterId: 'stabilized', ownerPlayerId: 'player-1', name: 'Stabilized', checkValues: {}, health: { currentHp: 7, maxHp: 12, majorWound: false, unconscious: false, dying: false, dead: false, stabilized: true } },
            { characterId: 'dying', ownerPlayerId: 'player-1', name: 'Dying', checkValues: {}, health: { currentHp: 0, maxHp: 12, majorWound: true, unconscious: true, dying: true, dead: false, stabilized: false } },
            { characterId: 'dead', ownerPlayerId: 'player-1', name: 'Dead', checkValues: {}, health: { currentHp: 0, maxHp: 12, majorWound: true, unconscious: false, dying: false, dead: true, stabilized: false } },
            { characterId: 'unconscious', ownerPlayerId: 'player-1', name: 'Unconscious', checkValues: {}, health: { currentHp: 7, maxHp: 12, majorWound: true, unconscious: true, dying: false, dead: false, stabilized: false } },
            { characterId: 'other', ownerPlayerId: 'player-2', name: 'Other', checkValues: {}, health: null },
          ],
        },
      },
    });

    const characterItems = wrapper.findAll('.character-list > li');
    expect(characterItems[0].text()).toContain('生命值 7 / 12 · 伤势稳定');
    expect(characterItems[1].text()).toContain('生命值 0 / 12 · 重伤 · 昏迷 · 濒死');
    expect(characterItems[2].text()).toContain('生命值 0 / 12 · 重伤 · 死亡');
    expect(characterItems[3].text()).toContain('生命值 7 / 12 · 重伤 · 昏迷');
    expect(characterItems[4].text()).toContain('生命值详情仅角色所属玩家可见。');
    expect(characterItems[4].text()).not.toMatch(/STABILIZED|DYING|DEAD|UNCONSCIOUS|伤势稳定|濒死|死亡|昏迷/);

    const forbiddenActions = /First Aid|Dying Round|Stabilize|Heal|Medicine|Damage|Kill|急救|濒死回合|稳定伤势|治疗|医学|伤害|击杀/i;
    const buttonText = wrapper.findAll('button').map((button) => button.text()).join(' ');
    expect(buttonText).not.toMatch(forbiddenActions);
    expect(Object.keys(api).join(' ')).not.toMatch(forbiddenActions);
    expect(resolveCheck).not.toHaveBeenCalled();
  });

  it('renders Attack and Pass only from projected actor affordances and targets', () => {
    const api = {} as RoomsApi;
    const wrapper = mount(LobbyView, {
      props: {
        currentPlayerId: 'player-1', busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'session-token',
        room: { roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'player-1', maxPlayers: 2, status: 'Open', revision: 1, players: [], aiConfiguration: null },
        gameSnapshot: {
          roomId: 'room-1', revision: 4, status: 'Active', createdAt: '2026-08-17T00:00:00Z', characters: [], lastCheck: null,
          combat: {
            active: true, round: 2, currentActorParticipantId: 'character-1',
            participants: [
              { participantId: 'character-1', characterId: 'character-1', label: 'Host', side: 'investigator', active: true, current: true, viewerOwned: true, stats: { dex: 80, fighting: 55, dodge: 45 } },
              { participantId: 'opponent-1', characterId: null, label: 'Cultist', side: 'opponent', active: true, current: false, viewerOwned: false, stats: null },
            ],
            lastExchange: { outcome: 'attacker_hits', winnerParticipantId: 'character-1', dispositionPending: true },
            pending: { role: 'attacker', status: 'awaiting_response' },
            viewerActions: { actorCharacterId: 'character-1', canMeleeAttack: true, canPass: true, eligibleTargetParticipantIds: ['opponent-1'], pendingResponse: null },
          },
        },
      },
    });

    expect(wrapper.text()).toContain('战斗 · 进行中');
    expect(wrapper.text()).toContain('回合 2');
    expect(wrapper.text()).toContain('当前行动者 Host');
    expect(wrapper.text()).toContain('行动顺序 Host → 邪教徒');
    expect(wrapper.text()).toContain('最近对抗 攻击方命中 · Host · 待结算');
    expect(wrapper.text()).toContain('等待 攻击方 · 等待回应');
    expect(wrapper.get('[data-testid="combat-target"]').text()).toContain('邪教徒');
    expect(wrapper.get('[data-testid="combat-attack"]').text()).toBe('攻击');
    expect(wrapper.get('[data-testid="combat-pass"]').text()).toBe('跳过');
    expect(wrapper.findAll('[data-testid^="combat-response-"]')).toHaveLength(0);
  });

  it('renders Dodge and Fight Back only from projected pending response values', () => {
    const wrapper = mount(LobbyView, {
      props: {
        currentPlayerId: 'player-1', busy: false, errorMessage: '', connectionStatus: 'connected', api: {} as RoomsApi, token: 'session-token',
        room: { roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'player-1', maxPlayers: 2, status: 'Open', revision: 1, players: [], aiConfiguration: null },
        gameSnapshot: {
          roomId: 'room-1', revision: 4, status: 'Active', createdAt: '2026-08-17T00:00:00Z', characters: [], lastCheck: null,
          combat: { active: true, round: 2, currentActorParticipantId: 'opponent-1', participants: [], lastExchange: null, pending: null, viewerActions: { actorCharacterId: null, canMeleeAttack: false, canPass: false, eligibleTargetParticipantIds: [], pendingResponse: { exchangeId: 'exchange-1', availableResponses: ['dodge', 'fight_back'] } } },
        },
      },
    });

    expect(wrapper.get('[data-testid="combat-response-dodge"]').text()).toBe('闪避');
    expect(wrapper.get('[data-testid="combat-response-fight_back"]').text()).toBe('反击');
    expect(wrapper.find('[data-testid="combat-attack"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="combat-pass"]').exists()).toBe(false);
  });

  it('never renders another viewer response choices or unprojected targets', () => {
    const wrapper = mount(LobbyView, {
      props: {
        currentPlayerId: 'player-1', busy: false, errorMessage: '', connectionStatus: 'connected', api: {} as RoomsApi, token: 'session-token',
        room: { roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'player-1', maxPlayers: 2, status: 'Open', revision: 1, players: [], aiConfiguration: null },
        gameSnapshot: {
          roomId: 'room-1', revision: 4, status: 'Active', createdAt: '2026-08-17T00:00:00Z', characters: [], lastCheck: null,
          combat: { active: true, round: 2, currentActorParticipantId: 'opponent-1', participants: [{ participantId: 'opponent-1', characterId: null, label: 'Cultist', side: 'opponent', active: true, current: true, viewerOwned: false, stats: null }], lastExchange: null, pending: null, viewerActions: { actorCharacterId: null, canMeleeAttack: false, canPass: false, eligibleTargetParticipantIds: [], pendingResponse: null } },
        },
      },
    });

    expect(wrapper.find('[data-testid="combat-target"]').exists()).toBe(false);
    expect(wrapper.findAll('[data-testid^="combat-response-"]')).toHaveLength(0);
  });

  it('submits one intent then waits for authoritative snapshot without optimistic combat changes', async () => {
    let resolveAttack: (snapshot: GameSnapshot) => void = () => undefined;
    const meleeAttack = vi.fn().mockImplementation(() => new Promise<GameSnapshot>((resolve) => { resolveAttack = resolve; }));
    const api = Object.assign({ meleeAttack }, {} as RoomsApi) as RoomsApi;
    const gameSnapshot: GameSnapshot = {
      roomId: 'room-1', revision: 4, status: 'Active', createdAt: '2026-08-17T00:00:00Z', characters: [], lastCheck: null,
      combat: { active: true, round: 2, currentActorParticipantId: 'character-1', participants: [{ participantId: 'opponent-1', characterId: null, label: 'Cultist', side: 'opponent', active: true, current: false, viewerOwned: false, stats: null }], lastExchange: null, pending: null, viewerActions: { actorCharacterId: 'character-guid', canMeleeAttack: true, canPass: false, eligibleTargetParticipantIds: ['opponent-1'], pendingResponse: null } },
    };
    const wrapper = mount(LobbyView, { props: { currentPlayerId: 'player-1', gameSnapshot, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'session-token', room: { roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'player-1', maxPlayers: 2, status: 'Open', revision: 1, players: [], aiConfiguration: null } } });

    await wrapper.get('[data-testid="combat-target"]').setValue('opponent-1');
    await wrapper.get('[data-testid="combat-attack"]').trigger('click');
    expect(meleeAttack).toHaveBeenCalledWith('room-1', 'session-token', { expectedGameRevision: 4, actorCharacterId: 'character-guid', targetParticipantId: 'opponent-1' });
    expect(wrapper.emitted('gameSnapshot')).toBeUndefined();
    resolveAttack({ ...gameSnapshot, revision: 5 });
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(wrapper.emitted('gameSnapshot')?.[0]).toEqual([{ ...gameSnapshot, revision: 5 }]);
  });

  it('refreshes on stale conflict and never automatically replays the intent', async () => {
    const meleeAttack = vi.fn().mockRejectedValue(new ApiRequestError(409, 'Room unavailable', 'stale_game_revision', 5));
    const getGame = vi.fn().mockResolvedValue({ roomId: 'room-1', revision: 5, status: 'Active', createdAt: '2026-08-17T00:00:00Z', characters: [], lastCheck: null });
    const api = Object.assign({ meleeAttack, getGame }, {} as RoomsApi) as RoomsApi;
    const wrapper = mount(LobbyView, { props: { currentPlayerId: 'player-1', gameSnapshot: { roomId: 'room-1', revision: 4, status: 'Active', createdAt: '2026-08-17T00:00:00Z', characters: [], lastCheck: null, combat: { active: true, round: 1, currentActorParticipantId: 'character-guid', participants: [], lastExchange: null, pending: null, viewerActions: { actorCharacterId: 'character-guid', canMeleeAttack: true, canPass: false, eligibleTargetParticipantIds: ['opponent-1'], pendingResponse: null } } }, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'session-token', room: { roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'player-1', maxPlayers: 2, status: 'Open', revision: 1, players: [], aiConfiguration: null } } });

    await wrapper.get('[data-testid="combat-target"]').setValue('opponent-1');
    await wrapper.get('[data-testid="combat-attack"]').trigger('click');
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(getGame).toHaveBeenCalledTimes(1);
    expect(meleeAttack).toHaveBeenCalledTimes(1);
    expect(wrapper.emitted('gameSnapshot')).toEqual([[{ roomId: 'room-1', revision: 5, status: 'Active', createdAt: '2026-08-17T00:00:00Z', characters: [], lastCheck: null }]]);
    expect(wrapper.text()).toContain('战斗状态已变化，请重新选择');
  });

  it('does not submit a locally selected target after a newer snapshot removes it from projected eligibility', async () => {
    const meleeAttack = vi.fn().mockResolvedValue({ roomId: 'room-1', revision: 6, status: 'Active', createdAt: '2026-08-17T00:00:00Z', characters: [], lastCheck: null });
    const api = Object.assign({ meleeAttack }, {} as RoomsApi) as RoomsApi;
    const initial: GameSnapshot = {
      roomId: 'room-1', revision: 4, status: 'Active', createdAt: '2026-08-17T00:00:00Z', characters: [], lastCheck: null,
      combat: { active: true, round: 1, currentActorParticipantId: 'character-guid', participants: [], lastExchange: null, pending: null, viewerActions: { actorCharacterId: 'character-guid', canMeleeAttack: true, canPass: false, eligibleTargetParticipantIds: ['opponent-1'], pendingResponse: null } },
    };
    const wrapper = mount(LobbyView, { props: { currentPlayerId: 'player-1', gameSnapshot: initial, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'session-token', room: { roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'player-1', maxPlayers: 2, status: 'Open', revision: 1, players: [], aiConfiguration: null } } });

    await wrapper.get('[data-testid="combat-target"]').setValue('opponent-1');
    const updated: GameSnapshot = {
      ...initial,
      revision: 5,
      combat: {
        ...initial.combat!,
        viewerActions: { ...initial.combat!.viewerActions!, eligibleTargetParticipantIds: [] },
      },
    };
    await wrapper.setProps({ gameSnapshot: updated });
    expect(wrapper.get('[data-testid="combat-attack"]').attributes('disabled')).toBeDefined();
    await wrapper.get('[data-testid="combat-attack"]').trigger('click');
    expect(meleeAttack).not.toHaveBeenCalled();
  });

  it('contains no End Damage or NPC actor controls', () => {
    const source = readFileSync(resolve(process.cwd(), 'src/components/LobbyView.vue'), 'utf8');
    expect(source).not.toMatch(/combat-(?:end|damage|npc)|End Combat|Apply Damage|NPC/i);
  });

  it('contains no client combat legality dice opposed damage turn or round calculation', () => {
    const source = readClientProductionSource(resolve(process.cwd(), 'src'));
    expect(source).not.toMatch(/\b(?:rollDice|parseDice|calculateInitiative|calculateEligibleTargets|resolveOpposed|calculateDamage|applyDamage|advanceTurn|advanceRound)\b/);
  });

  it('exposes only the approved encounter list and Start routes', () => {
    const methodNames = Object.getOwnPropertyNames(RoomsApi.prototype);
    expect(methodNames).toEqual(expect.arrayContaining(['getCombatEncounters', 'startCombat']));
    expect(methodNames).not.toEqual(expect.arrayContaining([
      'endCombat', 'damageCombat', 'resolveCombatDamage',
      'npcAttack', 'npcMeleeAttack', 'npcPass',
    ]));

    const source = readClientProductionSource(resolve(process.cwd(), 'src'));
    expect(source).not.toMatch(/combat\/(?:end|damage|resolve-damage)/i);
    expect(source).not.toMatch(/\bNpc\w*(?:Attack|Pass)\b|\b(?:Attack|Pass)\w*Npc\b/);
  });

  it('initializes every room member with combat-ready validated stats and health', async () => {
    const initializedSnapshot: GameSnapshot = {
      roomId: 'room-1',
      revision: 1,
      status: 'Active',
      createdAt: '2026-11-25T00:00:00Z',
      characters: [
        {
          characterId: 'host-char',
          ownerPlayerId: 'host',
          name: 'Host Character',
          checkValues: { spotHidden: 60, dex: 60, fighting_brawl: 50, dodge: 30, str: 55, siz: 55 },
          health: { currentHp: 12, maxHp: 12, majorWound: false, unconscious: false, dying: false, dead: false, stabilized: false },
        },
        {
          characterId: 'member-char',
          ownerPlayerId: 'member',
          name: 'Member Character',
          checkValues: {},
          health: null,
        },
      ],
      combat: null,
    };
    const api = {
      initializeGame: vi.fn().mockResolvedValue(initializedSnapshot),
      getCombatEncounters: vi.fn().mockResolvedValue([]),
    } as unknown as RoomsApi;
    const room = {
      roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'host', maxPlayers: 2, status: 'Open', revision: 1,
      players: [
        { playerId: 'host', nickname: 'Host', isHost: true, isReady: true, isConnected: true },
        { playerId: 'member', nickname: 'Member', isHost: false, isReady: true, isConnected: true },
      ],
      aiConfiguration: null,
    };
    const wrapper = mount(LobbyView, {
      props: { currentPlayerId: 'host', gameSnapshot: null, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'host-token', room },
    });

    const initButton = wrapper.findAll('button').find((button) => button.text().includes('初始化游戏'));
    expect(initButton).toBeDefined();
    await initButton!.trigger('click');
    await flushPromises();

    expect(api.initializeGame).toHaveBeenCalledWith('room-1', 'host-token', {
      characters: [
        {
          playerId: 'host',
          name: 'Host 的调查员',
          checkValues: { spotHidden: 60, dex: 60, fighting_brawl: 50, dodge: 30, str: 55, siz: 55 },
          health: { currentHp: 12, maxHp: 12, con: 60 },
        },
        {
          playerId: 'member',
          name: 'Member 的调查员',
          checkValues: { spotHidden: 60, dex: 60, fighting_brawl: 50, dodge: 30, str: 55, siz: 55 },
          health: { currentHp: 12, maxHp: 12, con: 60 },
        },
      ],
    });
    expect(wrapper.emitted('gameSnapshot')?.[0]).toEqual([initializedSnapshot]);
  });

  it('lets only the host choose an encounter and ordered member investigators to start Combat', async () => {
    const api = {
      getCombatEncounters: vi.fn().mockResolvedValue([{ encounterId: 'warehouse-ambush', label: 'Warehouse Ambush' }]),
      startCombat: vi.fn().mockResolvedValue({
        roomId: 'room-1', revision: 3, status: 'Active', createdAt: '2026-11-17T00:00:00Z',
        characters: [], combat: { active: true, round: 1, currentActorParticipantId: null, participants: [], lastExchange: null, pending: null },
      }),
    } as unknown as RoomsApi;
    const gameSnapshot: GameSnapshot = {
      roomId: 'room-1', revision: 1, status: 'Active', createdAt: '2026-11-17T00:00:00Z',
      characters: [
        { characterId: 'host-character', ownerPlayerId: 'host', name: 'Host Investigator', checkValues: {}, health: null },
        { characterId: 'member-character', ownerPlayerId: 'member', name: 'Member Investigator', checkValues: {}, health: null },
      ],
      combat: null,
    };
    const room = {
      roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'host', maxPlayers: 2, status: 'Open', revision: 1,
      players: [
        { playerId: 'host', nickname: 'Host', isHost: true, isReady: true, isConnected: true },
        { playerId: 'member', nickname: 'Member', isHost: false, isReady: true, isConnected: true },
      ], aiConfiguration: null,
    };
    const wrapper = mount(LobbyView, {
      props: { currentPlayerId: 'host', gameSnapshot, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'host-token', room },
    });
    await flushPromises();
    expect(api.getCombatEncounters).toHaveBeenCalledWith('room-1', 'host-token');
    expect(wrapper.find('[data-testid="combat-encounter"]').exists()).toBe(true);
    await wrapper.get('[data-testid="select-investigator-member-character"]').setValue(true);
    await wrapper.get('[data-testid="select-investigator-host-character"]').setValue(true);
    await wrapper.get('[data-testid="combat-encounter"]').setValue('warehouse-ambush');
    await wrapper.get('[data-testid="combat-start"]').trigger('click');
    await flushPromises();

    expect(api.startCombat).toHaveBeenCalledWith('room-1', 'host-token', expect.objectContaining({
      expectedGameRevision: 1,
      encounterId: 'warehouse-ambush',
      characterIds: ['member-character', 'host-character'],
    }));
    const request = vi.mocked(api.startCombat).mock.calls[0][2];
    expect(request.requestId).toMatch(/^[0-9a-f-]{36}$/i);

    const memberView = mount(LobbyView, {
      props: { currentPlayerId: 'member', gameSnapshot, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'member-token', room },
    });
    await flushPromises();
    expect(api.getCombatEncounters).toHaveBeenCalledTimes(1);
    expect(memberView.find('[data-testid="combat-start"]').exists()).toBe(false);
  });

  it('releases an invalid roster request so the Host can correct selection and submit a new request', async () => {
    const completed: GameSnapshot = {
      roomId: 'room-1', revision: 2, status: 'Active', createdAt: '2026-11-17T00:00:00Z',
      characters: [], combat: null,
    };
    const api = {
      getCombatEncounters: vi.fn().mockResolvedValue([{ encounterId: 'warehouse-ambush', label: 'Warehouse Ambush' }]),
      startCombat: vi.fn()
        .mockRejectedValueOnce(new ApiRequestError(409, 'Room unavailable', 'invalid_roster'))
        .mockResolvedValueOnce(completed),
      getGame: vi.fn(),
    } as unknown as RoomsApi;
    const room = {
      roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'host', maxPlayers: 2, status: 'Open', revision: 1,
      players: [
        { playerId: 'host', nickname: 'Host', isHost: true, isReady: true, isConnected: true },
        { playerId: 'member', nickname: 'Member', isHost: false, isReady: true, isConnected: true },
      ],
      aiConfiguration: null,
    };
    const initial: GameSnapshot = {
      roomId: 'room-1', revision: 1, status: 'Active', createdAt: '2026-11-17T00:00:00Z',
      characters: [
        { characterId: 'host-character', ownerPlayerId: 'host', name: 'Host Investigator', checkValues: {}, health: null },
        { characterId: 'member-character', ownerPlayerId: 'member', name: 'Member Investigator', checkValues: {}, health: null },
      ],
      combat: null,
    };
    const wrapper = mount(LobbyView, {
      props: { currentPlayerId: 'host', gameSnapshot: initial, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'host-token', room },
    });
    await flushPromises();
    await wrapper.get('[data-testid="combat-encounter"]').setValue('warehouse-ambush');
    await wrapper.get('[data-testid="select-investigator-host-character"]').setValue(true);
    await wrapper.get('[data-testid="combat-start"]').trigger('click');
    await flushPromises();

    const rejectedRequest = vi.mocked(api.startCombat).mock.calls[0][2];
    expect(wrapper.find('[data-testid="combat-start-retry"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="combat-start"]').exists()).toBe(true);
    await wrapper.get('[data-testid="select-investigator-host-character"]').setValue(false);
    await wrapper.get('[data-testid="select-investigator-member-character"]').setValue(true);
    await wrapper.get('[data-testid="combat-start"]').trigger('click');
    await flushPromises();

    const correctedRequest = vi.mocked(api.startCombat).mock.calls[1][2];
    expect(correctedRequest).toMatchObject({
      expectedGameRevision: 1,
      encounterId: 'warehouse-ambush',
      characterIds: ['member-character'],
    });
    expect(correctedRequest.requestId).not.toBe(rejectedRequest.requestId);
    expect(wrapper.emitted('gameSnapshot')?.at(-1)?.[0]).toEqual(completed);
  });

  it('refreshes after a stale Start revision and permits a new selection request', async () => {
    const refreshed: GameSnapshot = {
      roomId: 'room-1', revision: 2, status: 'Active', createdAt: '2026-11-17T00:00:00Z',
      characters: [
        { characterId: 'host-character', ownerPlayerId: 'host', name: 'Host Investigator', checkValues: {}, health: null },
      ],
      combat: null,
    };
    const api = {
      getCombatEncounters: vi.fn().mockResolvedValue([{ encounterId: 'warehouse-ambush', label: 'Warehouse Ambush' }]),
      startCombat: vi.fn()
        .mockRejectedValueOnce(new ApiRequestError(409, 'Room unavailable', 'stale_game_revision', 2))
        .mockResolvedValueOnce(refreshed),
      getGame: vi.fn().mockResolvedValue(refreshed),
    } as unknown as RoomsApi;
    const room = {
      roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'host', maxPlayers: 1, status: 'Open', revision: 1,
      players: [{ playerId: 'host', nickname: 'Host', isHost: true, isReady: true, isConnected: true }],
      aiConfiguration: null,
    };
    const initial: GameSnapshot = {
      ...refreshed,
      revision: 1,
    };
    const wrapper = mount(LobbyView, {
      props: { currentPlayerId: 'host', gameSnapshot: initial, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'host-token', room },
    });
    await flushPromises();
    await wrapper.get('[data-testid="combat-encounter"]').setValue('warehouse-ambush');
    await wrapper.get('[data-testid="select-investigator-host-character"]').setValue(true);
    await wrapper.get('[data-testid="combat-start"]').trigger('click');
    await flushPromises();

    const staleRequest = vi.mocked(api.startCombat).mock.calls[0][2];
    expect(api.getGame).toHaveBeenCalledWith('room-1', 'host-token');
    expect(wrapper.emitted('gameSnapshot')?.[0]).toEqual([refreshed]);
    expect(wrapper.find('[data-testid="combat-start-retry"]').exists()).toBe(false);
    await wrapper.setProps({ gameSnapshot: refreshed });
    await wrapper.get('[data-testid="combat-start"]').trigger('click');
    await flushPromises();

    const retried = vi.mocked(api.startCombat).mock.calls[1][2];
    expect(retried.expectedGameRevision).toBe(2);
    expect(retried.requestId).not.toBe(staleRequest.requestId);
  });

  it.each([
    new ApiRequestError(503, 'Server unavailable', 'request_in_progress'),
    new ApiRequestError(500, 'Server unavailable'),
    new Error('Connection interrupted'),
  ])('retains and retries the original Start request after uncertain failure %s and active SignalR snapshot', async (failure) => {
    const completed: GameSnapshot = {
      roomId: 'room-1', revision: 3, status: 'Active', createdAt: '2026-11-17T00:00:00Z',
      characters: [],
      combat: {
        active: true, round: 1, currentActorParticipantId: 'opponent:0', participants: [],
        lastExchange: null, pending: { role: 'observer', status: 'awaiting_response' },
      },
    };
    const api = {
      getCombatEncounters: vi.fn().mockResolvedValue([{ encounterId: 'warehouse-ambush', label: 'Warehouse Ambush' }]),
      startCombat: vi.fn()
        .mockRejectedValueOnce(failure)
        .mockResolvedValueOnce(completed),
      getGame: vi.fn(),
    } as unknown as RoomsApi;
    const room = {
      roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'host', maxPlayers: 2, status: 'Open', revision: 1,
      players: [{ playerId: 'host', nickname: 'Host', isHost: true, isReady: true, isConnected: true }],
      aiConfiguration: null,
    };
    const initial: GameSnapshot = {
      roomId: 'room-1', revision: 1, status: 'Active', createdAt: '2026-11-17T00:00:00Z',
      characters: [{ characterId: 'host-character', ownerPlayerId: 'host', name: 'Investigator', checkValues: {}, health: null }],
      combat: null,
    };
    const wrapper = mount(LobbyView, {
      props: { currentPlayerId: 'host', gameSnapshot: initial, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'host-token', room },
    });
    await flushPromises();
    await wrapper.get('[data-testid="combat-encounter"]').setValue('warehouse-ambush');
    await wrapper.get('[data-testid="select-investigator-host-character"]').setValue(true);
    await wrapper.get('[data-testid="combat-start"]').trigger('click');
    await flushPromises();
    const originalRequest = vi.mocked(api.startCombat).mock.calls[0][2];

    await wrapper.setProps({ gameSnapshot: completed });
    await flushPromises();

    expect(wrapper.find('[data-testid="combat-start-retry"]').exists()).toBe(true);
    await wrapper.get('[data-testid="combat-start-retry"]').trigger('click');
    await flushPromises();

    expect(vi.mocked(api.startCombat).mock.calls[1][2]).toEqual(originalRequest);
    expect(originalRequest).toMatchObject({ expectedGameRevision: 1, encounterId: 'warehouse-ambush', characterIds: ['host-character'] });
    expect(wrapper.emitted('gameSnapshot')?.at(-1)?.[0]).toEqual(completed);
  });

  it('clears pending Start retry on terminal 500 consistency failure and refreshes on 410 recovery expiry', async () => {
    const refreshed: GameSnapshot = {
      roomId: 'room-1', revision: 3, status: 'Active', createdAt: '2026-11-25T00:00:00Z',
      characters: [{ characterId: 'host-character', ownerPlayerId: 'host', name: 'Investigator', checkValues: {}, health: null }],
      combat: null,
    };
    const api = {
      getCombatEncounters: vi.fn().mockResolvedValue([{ encounterId: 'warehouse-ambush', label: 'Warehouse Ambush' }]),
      startCombat: vi.fn()
        .mockRejectedValueOnce(new ApiRequestError(500, 'Server unavailable', 'combat_consistency_failure'))
        .mockRejectedValueOnce(new ApiRequestError(410, 'Request failed')),
      getGame: vi.fn().mockResolvedValue(refreshed),
    } as unknown as RoomsApi;
    const room = {
      roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'host', maxPlayers: 1, status: 'Open', revision: 1,
      players: [{ playerId: 'host', nickname: 'Host', isHost: true, isReady: true, isConnected: true }],
      aiConfiguration: null,
    };
    const initial: GameSnapshot = {
      ...refreshed,
      revision: 1,
    };
    const wrapper = mount(LobbyView, {
      props: { currentPlayerId: 'host', gameSnapshot: initial, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'host-token', room },
    });
    await flushPromises();
    await wrapper.get('[data-testid="combat-encounter"]').setValue('warehouse-ambush');
    await wrapper.get('[data-testid="select-investigator-host-character"]').setValue(true);

    await wrapper.get('[data-testid="combat-start"]').trigger('click');
    await flushPromises();
    expect(wrapper.find('[data-testid="combat-start-retry"]').exists()).toBe(false);
    expect(wrapper.text()).toContain('服务暂不可用');

    await wrapper.get('[data-testid="combat-start"]').trigger('click');
    await flushPromises();
    expect(wrapper.find('[data-testid="combat-start-retry"]').exists()).toBe(false);
    expect(api.getGame).toHaveBeenCalledWith('room-1', 'host-token');
    expect(wrapper.text()).toContain('战斗启动恢复已过期，请查看当前游戏状态。');
  });

  it('renders only safe combat damage facts without damage authority controls', () => {
    const api = {} as RoomsApi;
    const wrapper = mount(LobbyView, {
      props: {
        currentPlayerId: 'player-1', busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'session-token',
        room: { roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'player-1', maxPlayers: 2, status: 'Open', revision: 1, players: [], aiConfiguration: null },
        gameSnapshot: {
          roomId: 'room-1', revision: 5, status: 'Active', createdAt: '2026-09-07T00:00:00Z', characters: [
            { characterId: 'character-1', ownerPlayerId: 'player-1', name: 'Host Character', checkValues: {}, health: { currentHp: 7, maxHp: 12, majorWound: true, unconscious: false, dying: false, dead: false, stabilized: false } },
          ], lastCheck: null,
          combat: {
            active: true, round: 3, currentActorParticipantId: 'opponent-1',
            participants: [
              { participantId: 'character-1', characterId: 'character-1', label: 'Host Character', side: 'investigator', active: true, current: false, viewerOwned: true, stats: { dex: 80, fighting: 55, dodge: 45 } },
              { participantId: 'opponent-1', characterId: null, label: 'Cultist', side: 'opponent', active: false, current: true, viewerOwned: false, stats: null },
            ],
            lastExchange: { outcome: 'attacker_hits', winnerParticipantId: 'character-1', dispositionPending: false },
            pending: null,
            lastDamage: { exchangeId: 'exchange-1', ownerParticipantId: 'character-1', targetParticipantId: 'opponent-1', outcome: 'damage_applied', netDamage: 4, targetDefeated: true },
          },
        },
      },
    });

    expect(wrapper.get('[data-testid="last-damage"]').text()).toContain('Host Character → 邪教徒 · 伤害已结算 · 净伤害 4 · 已击败');
    expect(wrapper.get('[data-testid="character-health"]').text()).toContain('生命值 7 / 12');
    expect(wrapper.get('[data-testid="combat-status"]').text()).toContain('当前行动者 邪教徒');
    expect(wrapper.get('[data-testid="combat-status"]').text()).toContain('行动顺序 Host Character → 邪教徒');

    const forbidden = /Roll Damage|Apply Damage|Damage Input|\bWeapon\b|\bArmor\b|\bAttack\b|\bDodge\b|Fight Back|\bPass\b|Start Combat|End Combat|掷伤害|应用伤害|伤害输入|武器|护甲|开始战斗|结束战斗|反击|闪避|跳过|攻击/i;
    expect(wrapper.findAll('button, input, textarea').map((element) => element.text()).join(' ')).not.toMatch(forbidden);
    expect(wrapper.text()).not.toMatch(/Roll Damage|Apply Damage|Damage Input|\bWeapon\b|\bArmor\b|\bAttack\b|\bDodge\b|Fight Back|\bPass\b|Start Combat|End Combat|掷伤害|应用伤害|伤害输入|武器|护甲|开始战斗|结束战斗|反击|闪避|跳过|攻击按钮/i);
    expect(Object.keys(api).join(' ')).not.toMatch(forbidden);
    expect(readFileSync(resolve(process.cwd(), 'src/components/LobbyView.vue'), 'utf8')).not.toMatch(/\b(?:rollDice|parseDice|calculateDamage|applyDamage)\b/i);
  });

  it.each([
    ['investigators_defeated', '调查员战败'],
    ['opposition_defeated', '敌方战败'],
    ['combat_ended_before_resolution', '战斗在结算前结束'],
    [null, '战斗结束'],
    [undefined, '战斗结束'],
    ['unexpected_internal_reason', '战斗结束'],
  ])('renders explicit terminal outcome %s as %s only when combat is inactive', (endReason, expectedLabel) => {
    const api = {
      getCombatEncounters: vi.fn().mockResolvedValue([]),
    } as unknown as RoomsApi;
    const room = {
      roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'host', maxPlayers: 2, status: 'Open', revision: 1,
      players: [
        { playerId: 'host', nickname: 'Host', isHost: true, isReady: true, isConnected: true },
        { playerId: 'member', nickname: 'Member', isHost: false, isReady: true, isConnected: true },
      ],
      aiConfiguration: null,
    };
    const inactiveWrapper = mount(LobbyView, {
      props: {
        currentPlayerId: 'member', busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'member-token', room,
        gameSnapshot: {
          roomId: 'room-1', revision: 7, status: 'Active', createdAt: '2026-12-01T00:00:00Z', characters: [], lastCheck: null,
          combat: {
            active: false, round: 3, currentActorParticipantId: null,
            participants: [
              { participantId: 'character-1', characterId: 'character-1', label: 'Member', side: 'investigator', active: true, current: false, viewerOwned: true, stats: { dex: 80, fighting: 55, dodge: 45 } },
              { participantId: 'opponent:0', characterId: null, label: 'Cultist', side: 'opponent', active: false, current: false, viewerOwned: false, stats: null },
            ],
            lastExchange: { outcome: 'defender_hits', winnerParticipantId: 'character-1', dispositionPending: false },
            pending: null,
            lastDamage: { exchangeId: 'exchange-1', ownerParticipantId: 'character-1', targetParticipantId: 'opponent:0', outcome: 'applied', netDamage: 3, targetDefeated: true },
            viewerActions: null,
            endReason: endReason as NonNullable<GameSnapshot['combat']>['endReason'],
          },
        },
      },
    });

    expect(inactiveWrapper.get('[data-testid="combat-outcome"]').text()).toBe(expectedLabel);
    expect(inactiveWrapper.get('[data-testid="combat-status"]').text()).not.toContain('当前行动者');
    expect(inactiveWrapper.get('[data-testid="combat-status"]').text()).toContain('回合 3');
    expect(inactiveWrapper.get('[data-testid="combat-status"]').text()).toContain('行动顺序 Member → 邪教徒');
    expect(inactiveWrapper.get('[data-testid="last-damage"]').text()).toContain('净伤害 3 · 已击败');
    if (endReason === 'unexpected_internal_reason') {
      expect(inactiveWrapper.text()).not.toContain('unexpected_internal_reason');
    }

    const activeWrapper = mount(LobbyView, {
      props: {
        currentPlayerId: 'member', busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'member-token', room,
        gameSnapshot: {
          roomId: 'room-1', revision: 7, status: 'Active', createdAt: '2026-12-01T00:00:00Z', characters: [], lastCheck: null,
          combat: {
            active: true, round: 3, currentActorParticipantId: 'character-1',
            participants: [
              { participantId: 'character-1', characterId: 'character-1', label: 'Member', side: 'investigator', active: true, current: true, viewerOwned: true, stats: { dex: 80, fighting: 55, dodge: 45 } },
            ],
            lastExchange: null,
            pending: null,
            viewerActions: null,
            endReason: endReason as NonNullable<GameSnapshot['combat']>['endReason'],
          },
        },
      },
    });

    expect(activeWrapper.find('[data-testid="combat-outcome"]').exists()).toBe(false);
    expect(activeWrapper.get('[data-testid="combat-status"]').text()).toContain('当前行动者 Member');
  });

  it('hides attack, pass, response, pending, and current actor controls when inactive even with malformed projected actions', () => {
    const api = {
      meleeAttack: vi.fn(),
      passCombatTurn: vi.fn(),
      respondToCombat: vi.fn(),
    } as unknown as RoomsApi;
    const wrapper = mount(LobbyView, {
      props: {
        currentPlayerId: 'member', busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'member-token',
        room: {
          roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'host', maxPlayers: 2, status: 'Open', revision: 1,
          players: [
            { playerId: 'host', nickname: 'Host', isHost: true, isReady: true, isConnected: true },
            { playerId: 'member', nickname: 'Member', isHost: false, isReady: true, isConnected: true },
          ],
          aiConfiguration: null,
        },
        gameSnapshot: {
          roomId: 'room-1', revision: 8, status: 'Active', createdAt: '2026-12-01T00:00:00Z', characters: [], lastCheck: null,
          combat: {
            active: false,
            round: 2,
            currentActorParticipantId: 'character-1',
            participants: [
              { participantId: 'character-1', characterId: 'character-1', label: 'Member', side: 'investigator', active: true, current: true, viewerOwned: true, stats: { dex: 80, fighting: 55, dodge: 45 } },
              { participantId: 'opponent:0', characterId: null, label: 'Cultist', side: 'opponent', active: false, current: false, viewerOwned: false, stats: null },
            ],
            lastExchange: null,
            pending: { role: 'defender', status: 'awaiting_response' },
            viewerActions: {
              actorCharacterId: 'character-1',
              canMeleeAttack: true,
              canPass: true,
              eligibleTargetParticipantIds: ['opponent:0'],
              pendingResponse: { exchangeId: 'exchange-1', availableResponses: ['dodge', 'fight_back'] },
            },
            endReason: 'opposition_defeated',
          },
        },
      },
    });

    expect(wrapper.get('[data-testid="combat-outcome"]').text()).toBe('敌方战败');
    expect(wrapper.get('[data-testid="combat-status"]').text()).not.toContain('当前行动者');
    expect(wrapper.get('[data-testid="combat-status"]').text()).not.toContain('等待 ');
    expect(wrapper.find('[data-testid="combat-target"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="combat-attack"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="combat-pass"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="combat-response-dodge"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="combat-response-fight_back"]').exists()).toBe(false);
  });

  it('shows Host Start panel after combat ends, hides it for non-Host, and clears terminal outcome when a fresh active combat begins', async () => {
    const api = {
      getCombatEncounters: vi.fn().mockResolvedValue([{ encounterId: 'warehouse-ambush', label: 'Warehouse Ambush' }]),
      startCombat: vi.fn(),
    } as unknown as RoomsApi;
    const room = {
      roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'host', maxPlayers: 2, status: 'Open', revision: 1,
      players: [
        { playerId: 'host', nickname: 'Host', isHost: true, isReady: true, isConnected: true },
        { playerId: 'member', nickname: 'Member', isHost: false, isReady: true, isConnected: true },
      ],
      aiConfiguration: null,
    };
    const activeSnapshot: GameSnapshot = {
      roomId: 'room-1', revision: 4, status: 'Active', createdAt: '2026-12-01T00:00:00Z',
      characters: [
        { characterId: 'host-character', ownerPlayerId: 'host', name: 'Host Investigator', checkValues: {}, health: { currentHp: 12, maxHp: 12, majorWound: false, unconscious: false, dying: false, dead: false, stabilized: false } },
      ],
      combat: {
        active: true, round: 1, currentActorParticipantId: 'character:host-character',
        participants: [
          { participantId: 'character:host-character', characterId: 'host-character', label: 'Host Investigator', side: 'investigator', active: true, current: true, viewerOwned: true, stats: { dex: 60, fighting: 50, dodge: 30 } },
          { participantId: 'opponent:0', characterId: null, label: 'Cultist', side: 'opponent', active: true, current: false, viewerOwned: false, stats: null },
        ],
        lastExchange: null, pending: null, viewerActions: null, endReason: null,
      },
    };
    const endedSnapshot: GameSnapshot = {
      ...activeSnapshot,
      revision: 5,
      combat: {
        ...activeSnapshot.combat!,
        active: false,
        currentActorParticipantId: null,
        participants: activeSnapshot.combat!.participants.map((p) => ({ ...p, current: false })),
        endReason: 'investigators_defeated',
      },
    };
    const nextActiveSnapshot: GameSnapshot = {
      ...activeSnapshot,
      revision: 6,
      combat: {
        ...activeSnapshot.combat!,
        active: true,
        round: 1,
        endReason: null,
      },
    };

    const hostWrapper = mount(LobbyView, {
      props: { currentPlayerId: 'host', gameSnapshot: activeSnapshot, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'host-token', room },
    });
    await flushPromises();
    expect(hostWrapper.find('[data-testid="combat-start-panel"]').exists()).toBe(false);
    expect(hostWrapper.find('[data-testid="combat-outcome"]').exists()).toBe(false);

    await hostWrapper.setProps({ gameSnapshot: endedSnapshot });
    await flushPromises();
    expect(hostWrapper.get('[data-testid="combat-outcome"]').text()).toBe('调查员战败');
    expect(hostWrapper.find('[data-testid="combat-start-panel"]').exists()).toBe(true);
    expect(hostWrapper.find('[data-testid="combat-start"]').exists()).toBe(true);
    expect(api.getCombatEncounters).toHaveBeenCalledWith('room-1', 'host-token');
    expect(api.startCombat).not.toHaveBeenCalled();

    await hostWrapper.setProps({ gameSnapshot: nextActiveSnapshot });
    await flushPromises();
    expect(hostWrapper.find('[data-testid="combat-outcome"]').exists()).toBe(false);
    expect(hostWrapper.find('[data-testid="combat-start-panel"]').exists()).toBe(false);
    expect(hostWrapper.get('[data-testid="combat-status"]').text()).toContain('战斗 · 进行中');
    expect(hostWrapper.get('[data-testid="combat-status"]').text()).toContain('当前行动者 Host Investigator');
    expect(hostWrapper.text()).not.toContain('调查员战败');

    const memberWrapper = mount(LobbyView, {
      props: { currentPlayerId: 'member', gameSnapshot: endedSnapshot, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'member-token', room },
    });
    await flushPromises();
    expect(memberWrapper.get('[data-testid="combat-outcome"]').text()).toBe('调查员战败');
    expect(memberWrapper.find('[data-testid="combat-start-panel"]').exists()).toBe(false);
    expect(memberWrapper.find('[data-testid="combat-start"]').exists()).toBe(false);
    expect(api.getCombatEncounters).toHaveBeenCalledTimes(1);
  });

  it('renders server-projected investigation action, submits exact three fields, and displays private result and clue', async () => {
    const discoveredSnapshot: GameSnapshot = {
      roomId: 'room-1',
      revision: 2,
      status: 'Active',
      createdAt: '2026-12-01T00:00:00Z',
      characters: [
        {
          characterId: 'member-char',
          ownerPlayerId: 'member',
          name: 'Member Investigator',
          checkValues: { spotHidden: 60 },
          health: { currentHp: 12, maxHp: 12, majorWound: false, unconscious: false, dying: false, dead: false, stabilized: false },
        },
      ],
      lastCheck: null,
      combat: null,
      investigation: {
        sceneId: 'warehouse-office', sceneLabel: '仓库办公室',
        availableActions: [],
        lastAttempt: {
          actionId: 'search-desk',
          checkId: 'check-1',
          characterId: 'member-char',
          checkKey: 'spotHidden',
          target: 60,
          roll: 20,
          successLevel: 'hard',
          passed: true,
          gameRevision: 2,
        },
        discoveredClues: [
          {
            clueId: 'shipping-note',
            title: '运输单据',
            text: '一张运输单据指向一次深夜送货。',
            sourceCheckId: 'check-1',
          },
        ],
      },
    };
    const api = {
      searchInvestigation: vi.fn().mockResolvedValue(discoveredSnapshot),
      getGame: vi.fn(),
    } as unknown as RoomsApi;
    const room = {
      roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'host', maxPlayers: 2, status: 'Open', revision: 1,
      players: [
        { playerId: 'host', nickname: 'Host', isHost: true, isReady: true, isConnected: true },
        { playerId: 'member', nickname: 'Member', isHost: false, isReady: true, isConnected: true },
      ],
      aiConfiguration: null,
    };
    const initialSnapshot: GameSnapshot = {
      ...discoveredSnapshot,
      revision: 1,
      investigation: {
        sceneId: 'warehouse-office', sceneLabel: '仓库办公室',
        availableActions: [
          { actionId: 'search-desk', label: '搜索办公桌', characterId: 'member-char' },
        ],
        lastAttempt: null,
        discoveredClues: [],
      },
    };

    const wrapper = mount(LobbyView, {
      props: { currentPlayerId: 'member', gameSnapshot: initialSnapshot, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'member-token', room },
    });

    expect(wrapper.get('[data-testid="investigation-panel"]').text()).toContain('仓库办公室');
    expect(wrapper.get('[data-testid="investigation-action-search-desk"]').text()).toContain('搜索办公桌');
    expect(wrapper.find('[data-testid="investigation-clues"]').exists()).toBe(false);
    expect(wrapper.get('[data-testid="investigation-no-clues"]').text()).toContain('尚未发现私人线索。');

    await wrapper.get('[data-testid="investigation-action-search-desk"]').trigger('click');
    await flushPromises();

    expect(api.searchInvestigation).toHaveBeenCalledTimes(1);
    expect(api.searchInvestigation).toHaveBeenCalledWith('room-1', 'member-token', {
      expectedGameRevision: 1,
      characterId: 'member-char',
      actionId: 'search-desk',
    });
    expect(wrapper.emitted('gameSnapshot')?.[0]).toEqual([discoveredSnapshot]);

    await wrapper.setProps({ gameSnapshot: discoveredSnapshot });
    expect(wrapper.find('[data-testid="investigation-action-search-desk"]').exists()).toBe(false);
    expect(wrapper.get('[data-testid="investigation-attempt"]').text()).toContain('侦查');
    expect(wrapper.get('[data-testid="investigation-attempt"]').text()).toContain('成功');
    expect(wrapper.get('[data-testid="investigation-clue-shipping-note"]').text()).toContain('一张运输单据指向一次深夜送货。');

    const noInvestigationView = mount(LobbyView, {
      props: {
        currentPlayerId: 'host',
        gameSnapshot: { ...discoveredSnapshot, investigation: null },
        busy: false,
        errorMessage: '',
        connectionStatus: 'connected',
        api: { getCombatEncounters: vi.fn().mockResolvedValue([]) } as unknown as RoomsApi,
        token: 'host-token',
        room,
      },
    });
    await flushPromises();
    expect(noInvestigationView.find('[data-testid="investigation-panel"]').exists()).toBe(false);
    expect(noInvestigationView.text()).not.toContain('深夜送货');
  });

  it.each([
    ['stale conflict', new ApiRequestError(409, 'Room unavailable', 'stale_game_revision', 2), '游戏状态已变化，请查看当前状态后重新选择。'],
    ['503 publication failure', new ApiRequestError(503, 'Server unavailable', 'investigation_publication_failed'), '无法确认调查结果，已刷新游戏状态。'],
    ['500 consistency failure', new ApiRequestError(500, 'Server unavailable', 'investigation_consistency_failure'), '无法确认调查结果，已刷新游戏状态。'],
    ['transport failure', new ApiRequestError(0, 'Network error'), '无法确认调查结果，已刷新游戏状态。'],
  ])('refreshes once via GET without auto-retrying investigation on %s', async (_label, failure, expectedMessage) => {
    const refreshed: GameSnapshot = {
      roomId: 'room-1',
      revision: 2,
      status: 'Active',
      createdAt: '2026-12-01T00:00:00Z',
      characters: [
        {
          characterId: 'member-char',
          ownerPlayerId: 'member',
          name: 'Member Investigator',
          checkValues: { spotHidden: 60 },
          health: { currentHp: 12, maxHp: 12, majorWound: false, unconscious: false, dying: false, dead: false, stabilized: false },
        },
      ],
      combat: null,
      investigation: {
        sceneId: 'warehouse-office', sceneLabel: '仓库办公室',
        availableActions: [],
        lastAttempt: {
          actionId: 'search-desk',
          checkId: 'check-2',
          characterId: 'member-char',
          checkKey: 'spotHidden',
          target: 60,
          roll: 45,
          successLevel: 'regular',
          passed: false,
          gameRevision: 2,
        },
        discoveredClues: [],
      },
    };
    const api = {
      searchInvestigation: vi.fn().mockRejectedValueOnce(failure),
      getGame: vi.fn().mockResolvedValueOnce(refreshed),
    } as unknown as RoomsApi;
    const room = {
      roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'host', maxPlayers: 2, status: 'Open', revision: 1,
      players: [
        { playerId: 'host', nickname: 'Host', isHost: true, isReady: true, isConnected: true },
        { playerId: 'member', nickname: 'Member', isHost: false, isReady: true, isConnected: true },
      ],
      aiConfiguration: null,
    };
    const initial: GameSnapshot = {
      ...refreshed,
      revision: 1,
      investigation: {
        sceneId: 'warehouse-office', sceneLabel: '仓库办公室',
        availableActions: [
          { actionId: 'search-desk', label: '搜索办公桌', characterId: 'member-char' },
        ],
        lastAttempt: null,
        discoveredClues: [],
      },
    };

    const wrapper = mount(LobbyView, {
      props: { currentPlayerId: 'member', gameSnapshot: initial, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'member-token', room },
    });

    await wrapper.get('[data-testid="investigation-action-search-desk"]').trigger('click');
    await flushPromises();

    expect(api.searchInvestigation).toHaveBeenCalledTimes(1);
    expect(api.getGame).toHaveBeenCalledTimes(1);
    expect(api.getGame).toHaveBeenCalledWith('room-1', 'member-token');
    expect(wrapper.emitted('gameSnapshot')?.[0]).toEqual([refreshed]);
    expect(wrapper.text()).toContain(expectedMessage);
  });

  it('renders projected exit button, submits exact three travel fields, hides old exit/action, and retains previous clues across scenes', async () => {
    const firstClue = {
      clueId: 'shipping-note',
      title: '运输单据',
      text: '一张运输单据指向一次深夜送货。',
      sourceCheckId: 'check-1',
    };
    const secondClue = {
      clueId: 'crate-marking',
      title: '货箱标记',
      text: '一个货箱上有粉笔标记，指明下一批货物。',
      sourceCheckId: 'check-2',
    };
    const baseCharacter = {
      characterId: 'member-char',
      ownerPlayerId: 'member',
      name: 'Member Investigator',
      checkValues: { spotHidden: 60 },
      health: { currentHp: 12, maxHp: 12, majorWound: false, unconscious: false, dying: false, dead: false, stabilized: false },
    };
    const room = {
      roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'host', maxPlayers: 2, status: 'Open', revision: 1,
      players: [
        { playerId: 'host', nickname: 'Host', isHost: true, isReady: true, isConnected: true },
        { playerId: 'member', nickname: 'Member', isHost: false, isReady: true, isConnected: true },
      ],
      aiConfiguration: null,
    };
    const officeWithClue: GameSnapshot = {
      roomId: 'room-1',
      revision: 2,
      status: 'Active',
      createdAt: '2026-12-01T00:00:00Z',
      characters: [baseCharacter],
      lastCheck: null,
      combat: null,
      investigation: {
        sceneId: 'warehouse-office', sceneLabel: '仓库办公室',
        availableActions: [],
        availableExits: [
          { exitId: 'to-loading-bay', label: '前往装卸区', characterId: 'member-char', destinationSceneId: 'loading-bay' },
        ],
        lastAttempt: {
          actionId: 'search-desk',
          checkId: 'check-1',
          characterId: 'member-char',
          checkKey: 'spotHidden',
          target: 60,
          roll: 20,
          successLevel: 'hard',
          passed: true,
          gameRevision: 2,
        },
        discoveredClues: [firstClue],
      },
    };
    const movedSnapshot: GameSnapshot = {
      ...officeWithClue,
      revision: 3,
      investigation: {
        sceneId: 'loading-bay', sceneLabel: '装卸区',
        availableActions: [
          { actionId: 'search-crates', label: '搜索货箱', characterId: 'member-char' },
        ],
        availableExits: [],
        lastAttempt: officeWithClue.investigation!.lastAttempt,
        discoveredClues: [firstClue],
      },
    };
    const bothCluesSnapshot: GameSnapshot = {
      ...movedSnapshot,
      revision: 4,
      investigation: {
        sceneId: 'loading-bay', sceneLabel: '装卸区',
        availableActions: [],
        availableExits: [],
        lastAttempt: {
          actionId: 'search-crates',
          checkId: 'check-2',
          characterId: 'member-char',
          checkKey: 'spotHidden',
          target: 60,
          roll: 15,
          successLevel: 'hard',
          passed: true,
          gameRevision: 4,
        },
        discoveredClues: [firstClue, secondClue],
      },
    };
    const api = {
      travelInvestigation: vi.fn().mockResolvedValueOnce(movedSnapshot),
      searchInvestigation: vi.fn().mockResolvedValueOnce(bothCluesSnapshot),
      getGame: vi.fn(),
    } as unknown as RoomsApi;

    const wrapper = mount(LobbyView, {
      props: { currentPlayerId: 'member', gameSnapshot: officeWithClue, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'member-token', room },
    });

    expect(wrapper.get('[data-testid="investigation-exit-to-loading-bay"]').text()).toContain('前往装卸区');
    await wrapper.get('[data-testid="investigation-exit-to-loading-bay"]').trigger('click');
    await flushPromises();

    expect(api.travelInvestigation).toHaveBeenCalledTimes(1);
    expect(api.travelInvestigation).toHaveBeenCalledWith('room-1', 'member-token', {
      expectedGameRevision: 2,
      characterId: 'member-char',
      exitId: 'to-loading-bay',
    });
    expect(wrapper.emitted('gameSnapshot')?.[0]).toEqual([movedSnapshot]);

    await wrapper.setProps({ gameSnapshot: movedSnapshot });
    expect(wrapper.get('[data-testid="investigation-panel"]').text()).toContain('装卸区');
    expect(wrapper.find('[data-testid="investigation-exit-to-loading-bay"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="investigation-action-search-desk"]').exists()).toBe(false);
    expect(wrapper.get('[data-testid="investigation-action-search-crates"]').text()).toContain('搜索货箱');
    expect(wrapper.get('[data-testid="investigation-clue-shipping-note"]').text()).toContain('一张运输单据指向一次深夜送货。');

    await wrapper.get('[data-testid="investigation-action-search-crates"]').trigger('click');
    await flushPromises();
    expect(api.searchInvestigation).toHaveBeenCalledTimes(1);
    await wrapper.setProps({ gameSnapshot: bothCluesSnapshot });
    expect(wrapper.get('[data-testid="investigation-clue-shipping-note"]').text()).toContain('运输单据');
    expect(wrapper.get('[data-testid="investigation-clue-crate-marking"]').text()).toContain('一个货箱上有粉笔标记，指明下一批货物。');

    const clientSource = readClientProductionSource(resolve(process.cwd(), 'src'));
    expect(clientSource).not.toContain('warehouse-office');
    expect(clientSource).not.toContain('loading-bay');
    expect(clientSource).not.toContain('to-loading-bay');
    expect(clientSource).not.toContain('search-crates');
    expect(clientSource).not.toContain('crate-marking');
    expect(clientSource).not.toContain('chalk mark');
    expect(clientSource).not.toContain('深夜送货');
    expect(clientSource).not.toContain('粉笔标记');
  });

  it.each([
    ['stale conflict', new ApiRequestError(409, 'Room unavailable', 'stale_game_revision', 3), '游戏状态已变化，请查看当前状态后重新选择。'],
    ['state conflict', new ApiRequestError(409, 'Room unavailable', 'investigation_state_conflict', 2), '游戏状态已变化，请查看当前状态后重新选择。'],
    ['503 publication failure', new ApiRequestError(503, 'Server unavailable', 'investigation_publication_failed'), '无法确认场景切换，已刷新游戏状态。'],
    ['500 consistency failure', new ApiRequestError(500, 'Server unavailable', 'investigation_consistency_failure'), '无法确认场景切换，已刷新游戏状态。'],
    ['transport failure', new ApiRequestError(0, 'Network error'), '无法确认场景切换，已刷新游戏状态。'],
  ])('refreshes once via GET without auto-retrying investigation travel on %s', async (_label, failure, expectedMessage) => {
    const refreshed: GameSnapshot = {
      roomId: 'room-1',
      revision: 3,
      status: 'Active',
      createdAt: '2026-12-01T00:00:00Z',
      characters: [
        {
          characterId: 'member-char',
          ownerPlayerId: 'member',
          name: 'Member Investigator',
          checkValues: { spotHidden: 60 },
          health: { currentHp: 12, maxHp: 12, majorWound: false, unconscious: false, dying: false, dead: false, stabilized: false },
        },
      ],
      combat: null,
      investigation: {
        sceneId: 'loading-bay', sceneLabel: '装卸区',
        availableActions: [
          { actionId: 'search-crates', label: '搜索货箱', characterId: 'member-char' },
        ],
        availableExits: [],
        lastAttempt: null,
        discoveredClues: [],
      },
    };
    const api = {
      travelInvestigation: vi.fn().mockRejectedValueOnce(failure),
      getGame: vi.fn().mockResolvedValueOnce(refreshed),
    } as unknown as RoomsApi;
    const room = {
      roomId: 'room-1', inviteCode: 'NIGHT-42', hostPlayerId: 'host', maxPlayers: 2, status: 'Open', revision: 1,
      players: [
        { playerId: 'host', nickname: 'Host', isHost: true, isReady: true, isConnected: true },
        { playerId: 'member', nickname: 'Member', isHost: false, isReady: true, isConnected: true },
      ],
      aiConfiguration: null,
    };
    const initial: GameSnapshot = {
      ...refreshed,
      revision: 2,
      investigation: {
        sceneId: 'warehouse-office', sceneLabel: '仓库办公室',
        availableActions: [],
        availableExits: [
          { exitId: 'to-loading-bay', label: '前往装卸区', characterId: 'member-char', destinationSceneId: 'loading-bay' },
        ],
        lastAttempt: null,
        discoveredClues: [],
      },
    };

    const wrapper = mount(LobbyView, {
      props: { currentPlayerId: 'member', gameSnapshot: initial, busy: false, errorMessage: '', connectionStatus: 'connected', api, token: 'member-token', room },
    });

    await wrapper.get('[data-testid="investigation-exit-to-loading-bay"]').trigger('click');
    await flushPromises();

    expect(api.travelInvestigation).toHaveBeenCalledTimes(1);
    expect(api.getGame).toHaveBeenCalledTimes(1);
    expect(api.getGame).toHaveBeenCalledWith('room-1', 'member-token');
    expect(wrapper.emitted('gameSnapshot')?.[0]).toEqual([refreshed]);
    expect(wrapper.text()).toContain(expectedMessage);
  });
});

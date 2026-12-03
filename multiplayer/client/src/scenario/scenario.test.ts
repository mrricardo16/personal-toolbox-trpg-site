import { describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { readFileSync, readdirSync } from 'node:fs';
import { resolve } from 'node:path';
import ScenarioSelectorPanel from './ScenarioSelectorPanel.vue';
import ScenarioSceneView from './ScenarioSceneView.vue';
import { ApiClient } from '../api/client';
import { RoomsApi } from '../api/rooms';
import RoomScenarioSetup from '../components/RoomScenarioSetup.vue';
import LobbyView from '../components/LobbyView.vue';
import type { GameSnapshot } from '../contracts/rooms';
import {
  MAX_SCENARIO_IMPORT_BYTES,
  ScenarioClientError,
  formatScenarioErrorMessage,
  isValidScenarioRef,
  validateImportDraft,
  type ScenarioAdapterClient,
  type ScenarioAuthorImportPreview,
  type ScenarioPublicSummary,
  type ScenarioViewerProjection,
} from './contracts';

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

const VALID_HASH = 'a'.repeat(64);

const sampleSummary: ScenarioPublicSummary = {
  ref: { scenarioId: 'demo-story', version: 1, contentSha256: VALID_HASH },
  schemaVersion: 1,
  title: '雨夜档案室',
  system: 'coc7',
  metadata: {
    era: '1920s',
    difficulty: '普通',
    themes: ['调查', '失败前进'],
    estimatedMinutes: 60,
    recommendedSkills: ['spot_hidden', 'library_use'],
  },
  briefing: {
    subtitle: '失踪的登记簿',
    era: '1928 年秋',
    playerRole: '受托核查档案的调查员。',
    premise: '城东旧档案室在停电后遗失了一册关键卷宗。',
    knownFacts: ['值班员声称当晚门锁完好。'],
    objectives: ['查明卷宗去向。'],
    opening: '雨幕笼罩着石阶，铁门半掩着。',
    contentNote: '无剧透公开提要。',
  },
  sceneCount: 3,
  endingCount: 2,
};

const samplePreview: ScenarioAuthorImportPreview = {
  ref: sampleSummary.ref,
  schemaVersion: 1,
  wasAlreadyPresent: false,
  title: sampleSummary.title,
  system: 'coc7',
  initialSceneId: 'hall',
  hasKeeperGuide: true,
  metadata: sampleSummary.metadata,
  briefing: sampleSummary.briefing,
  sceneCount: 3,
  endingCount: 2,
  actionCount: 1,
  exitCount: 2,
  publicEventCount: 1,
  privateClueCount: 1,
  scenes: [
    {
      sceneId: 'hall',
      title: '档案大厅',
      isEnding: false,
      endingOutcome: null,
      hasKeeperNotes: true,
      actions: [
        {
          actionId: 'inspect-shelf',
          label: '检索档案架',
          skillId: 'spot_hidden',
          runtimeCheckKey: 'spotHidden',
          difficulty: 'regular',
          hasPrivateClueReward: true,
          grantsPublicEventId: 'ev-vault-open',
        },
      ],
      exits: [
        {
          exitId: 'to-vault',
          label: '进入密库',
          targetSceneId: 'ending-ok',
          requiredPublicEventIds: ['ev-vault-open'],
        },
        {
          exitId: 'to-retreat',
          label: '结束调查撤离',
          targetSceneId: 'ending-fail',
          requiredPublicEventIds: [],
        },
      ],
      npcs: [
        {
          npcId: 'npc-guard',
          name: '值班员',
          publicDescriptor: '提着手电筒，神情紧张。',
          attitude: '戒备',
          hasKeeperNotes: true,
        },
      ],
    },
    {
      sceneId: 'ending-ok',
      title: '结局：卷宗归位',
      isEnding: true,
      endingOutcome: 'resolved',
      hasKeeperNotes: false,
      actions: [],
      exits: [],
      npcs: [],
    },
    {
      sceneId: 'ending-fail',
      title: '结局：空手撤离',
      isEnding: true,
      endingOutcome: 'failure',
      hasKeeperNotes: false,
      actions: [],
      exits: [],
      npcs: [],
    },
  ],
};

const sampleProjection: ScenarioViewerProjection = {
  scenarioRef: sampleSummary.ref,
  scenarioTitle: sampleSummary.title,
  briefing: sampleSummary.briefing,
  progressionRevision: 2,
  transitionCount: 1,
  currentScene: {
    sceneId: 'hall',
    title: '档案大厅',
    publicDescription: '一排排木质档案柜矗立在昏暗走廊两侧。',
    isEnding: false,
    endingOutcome: null,
    endingSummary: null,
    npcs: [
      {
        npcId: 'npc-guard',
        name: '值班员',
        publicDescriptor: '提着手电筒，神情紧张。',
        attitude: '戒备',
      },
    ],
  },
  availableActions: [
    {
      actionId: 'inspect-shelf',
      label: '检索档案架',
      skillId: 'spot_hidden',
      runtimeCheckKey: 'spotHidden',
      difficulty: 'regular',
    },
  ],
  availableExits: [
    {
      exitId: 'to-retreat',
      label: '结束调查撤离',
      targetSceneId: 'ending-fail',
    },
  ],
  triggeredPublicEvents: [],
  viewerLastAttempt: {
    sceneId: 'hall',
    actionId: 'inspect-shelf',
    actionLabel: '检索档案架',
    characterId: 'char-1',
    checkId: 'check-1',
    skillId: 'spot_hidden',
    runtimeCheckKey: 'spotHidden',
    difficulty: 'regular',
    target: 60,
    roll: 24,
    successLevel: 'hard',
    passed: true,
    progressionRevision: 2,
  },
  viewerDiscoveredClues: [
    {
      clueId: 'clue-receipt',
      sceneId: 'hall',
      title: '借阅收据',
      text: '收据上签着一个陌生的代号。',
      sourceCheckId: 'check-1',
    },
  ],
};

describe('scenario contracts and standalone Vue views', () => {
  it('validates ScenarioRef shape and client draft size/JSON pre-checks', () => {
    expect(isValidScenarioRef(sampleSummary.ref)).toBe(true);
    expect(isValidScenarioRef({ scenarioId: 'bad id', version: 1, contentSha256: VALID_HASH })).toBe(false);
    expect(isValidScenarioRef({ scenarioId: 'ok-id', version: 0, contentSha256: VALID_HASH })).toBe(false);
    expect(isValidScenarioRef({ scenarioId: 'ok-id', version: 1, contentSha256: 'A'.repeat(64) })).toBe(false);

    expect(validateImportDraft('').valid).toBe(false);
    expect(validateImportDraft('[]').valid).toBe(false);
    expect(validateImportDraft('{bad json').valid).toBe(false);
    expect(validateImportDraft(`{"a":"${'x'.repeat(MAX_SCENARIO_IMPORT_BYTES)}"}`).valid).toBe(false);
    expect(validateImportDraft('{"schemaVersion":1}').valid).toBe(true);
  });

  it('allows host to preview server import result, confirm import, and select scenario', async () => {
    const client: ScenarioAdapterClient = {
      previewImport: vi.fn().mockResolvedValueOnce(samplePreview),
      importScenario: vi.fn().mockResolvedValueOnce({ ...samplePreview, wasAlreadyPresent: true }),
      selectScenario: vi.fn().mockResolvedValueOnce(sampleSummary),
    };

    const wrapper = mount(ScenarioSelectorPanel, {
      props: {
        isHost: true,
        catalog: [sampleSummary],
        selectedRef: null,
        client,
      },
    });

    expect(wrapper.get('[data-testid="scenario-public-briefing"]').text()).toContain('受托核查档案的调查员。');

    const rawJson = JSON.stringify({ schemaVersion: 1, title: '客户端草稿不会直接显示' });
    await wrapper.get('[data-testid="scenario-json-input"]').setValue(rawJson);
    await wrapper.get('[data-testid="scenario-preview-btn"]').trigger('click');
    await flushPromises();

    expect(client.previewImport).toHaveBeenCalledWith(rawJson);
    const previewBox = wrapper.get('[data-testid="scenario-author-preview"]').text();
    expect(previewBox).toContain('雨夜档案室');
    expect(previewBox).toContain('含主持总览（仅服务端保存）');
    expect(previewBox).toContain('含隐藏线索');
    expect(previewBox).not.toContain('客户端草稿不会直接显示');

    await wrapper.get('[data-testid="scenario-import-btn"]').trigger('click');
    await flushPromises();
    expect(client.importScenario).toHaveBeenCalledWith(rawJson);
    expect(wrapper.emitted('imported')?.[0]?.[0]).toEqual({ ...samplePreview, wasAlreadyPresent: true });
    expect(wrapper.get('[data-testid="scenario-status"]').text()).toContain('幂等完成');

    await wrapper.get('[data-testid="scenario-select-btn-demo-story-v1"]').trigger('click');
    await flushPromises();
    expect(client.selectScenario).toHaveBeenCalledWith(sampleSummary.ref);
    expect(wrapper.emitted('select')?.[0]?.[0]).toEqual(sampleSummary.ref);
  });

  it('hides host import and selection controls from non-host members', () => {
    const wrapper = mount(ScenarioSelectorPanel, {
      props: {
        isHost: false,
        catalog: [sampleSummary],
        selectedRef: sampleSummary.ref,
      },
    });

    expect(wrapper.find('[data-testid="scenario-host-import"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="scenario-select-btn-demo-story-v1"]').exists()).toBe(false);
    expect(wrapper.get('[data-testid="scenario-member-readonly-note"]').text()).toContain('仅房主可导入或选定剧本');
    expect(wrapper.get('[data-testid="scenario-public-briefing"]').text()).toContain('无剧透公开提要。');
  });

  it('surfaces safe localized errors for invalid drafts and server rejections', async () => {
    const client: ScenarioAdapterClient = {
      previewImport: vi.fn().mockRejectedValueOnce(new ScenarioClientError('version_conflict')),
      importScenario: vi.fn().mockRejectedValueOnce(new ScenarioClientError('fail_forward_path_missing', '$.scenes')),
      selectScenario: vi.fn(),
    };

    const wrapper = mount(ScenarioSelectorPanel, {
      props: { isHost: true, catalog: [], client },
    });

    // Empty draft rejected before calling server.
    await wrapper.get('[data-testid="scenario-preview-btn"]').trigger('click');
    expect(wrapper.get('[data-testid="scenario-error"]').text()).toContain('请先输入或载入剧本 JSON 内容');
    expect(client.previewImport).not.toHaveBeenCalled();

    // Server version conflict shown safely.
    await wrapper.get('[data-testid="scenario-json-input"]').setValue('{"schemaVersion":1}');
    await wrapper.get('[data-testid="scenario-preview-btn"]').trigger('click');
    await flushPromises();
    expect(wrapper.get('[data-testid="scenario-error"]').text()).toContain('相同剧本 ID 与版本号已存在');

    // Server fail-forward error shown safely with path.
    await wrapper.get('[data-testid="scenario-import-btn"]').trigger('click');
    await flushPromises();
    expect(wrapper.get('[data-testid="scenario-error"]').text()).toContain('失败前进路线');
    expect(wrapper.get('[data-testid="scenario-error"]').text()).toContain('$.scenes');
  });

  it('renders public scene projection with safe text interpolation and emits action/exit intents', async () => {
    const xssProjection: ScenarioViewerProjection = {
      ...sampleProjection,
      currentScene: {
        ...sampleProjection.currentScene,
        publicDescription: '<script>window.__xss=1</script>走廊尽头有一扇铁门。',
      },
    };

    const wrapper = mount(ScenarioSceneView, {
      props: { projection: xssProjection },
    });

    expect(wrapper.find('script').exists()).toBe(false);
    expect(wrapper.get('[data-testid="scenario-public-description"]').text()).toContain('<script>window.__xss=1</script>');
    expect(wrapper.get('[data-testid="scenario-npc-npc-guard"]').text()).toContain('值班员');
    expect(wrapper.get('[data-testid="scenario-clue-clue-receipt"]').text()).toContain('收据上签着一个陌生的代号。');
    expect(wrapper.find('[data-testid="scenario-exit-to-vault"]').exists()).toBe(false);

    await wrapper.get('[data-testid="scenario-action-inspect-shelf"]').trigger('click');
    await wrapper.get('[data-testid="scenario-exit-to-retreat"]').trigger('click');
    expect(wrapper.emitted('attemptAction')?.[0]).toEqual(['inspect-shelf']);
    expect(wrapper.emitted('travelExit')?.[0]).toEqual(['to-retreat']);

    // Explicit failure ending renders banner and omits actions/exits.
    await wrapper.setProps({
      projection: {
        ...sampleProjection,
        currentScene: {
          sceneId: 'ending-fail',
          title: '结局：空手撤离',
          publicDescription: '你在暴雨前离开了现场。',
          isEnding: true,
          endingOutcome: 'failure',
          endingSummary: '案件暂未侦破，但全员安全撤离。',
          npcs: [],
        },
        availableActions: [],
        availableExits: [],
      },
    });
    expect(wrapper.get('[data-testid="scenario-ending-banner"]').text()).toContain('失败撤离');
    expect(wrapper.find('[data-testid="scenario-actions-block"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="scenario-exits-block"]').exists()).toBe(false);
  });

  it('contains no hidden server secrets and no unsafe HTML rendering in client production source', () => {
    const scenarioSource = readClientProductionSource(resolve(process.cwd(), 'src/scenario'));
    const allClientSource = readClientProductionSource(resolve(process.cwd(), 'src'));

    expect(scenarioSource).not.toContain('v-html');
    expect(scenarioSource).not.toContain('innerHTML');

    // Server-side example scenario secrets must never be bundled in client production files.
    const forbiddenSecrets = [
      'clocktower-bell-case',
      '静默钟楼的第七声',
      '【仅服务端秘密】',
      '镇流共振器',
      '螺旋细纹',
      'clue-torn-log',
      'clue-resonance-core',
    ];
    for (const secret of forbiddenSecrets) {
      expect(allClientSource).not.toContain(secret);
    }
  });
});

describe('room scenario API adapter', () => {
  it('sends displayed scenario actions and exits with the viewer character and current game revision', async () => {
    const snapshot: GameSnapshot = {
      roomId: 'room-42',
      revision: 9,
      status: 'Active',
      createdAt: '2026-12-02T00:00:00Z',
      characters: [
        { characterId: 'other-character', ownerPlayerId: 'host', name: 'Host', checkValues: {}, health: null },
        { characterId: 'own-character', ownerPlayerId: 'member', name: 'Member', checkValues: { spotHidden: 60 }, health: null },
      ],
      scenario: sampleProjection,
    };
    const api = {
      getNarrative: vi.fn().mockResolvedValue(null),
      searchInvestigation: vi.fn().mockResolvedValue({ ...snapshot, revision: 10 }),
      travelInvestigation: vi.fn().mockResolvedValue({ ...snapshot, revision: 11 }),
    } as unknown as RoomsApi;
    const wrapper = mount(LobbyView, {
      props: {
        room: {
          roomId: snapshot.roomId, inviteCode: 'ROOM42', hostPlayerId: 'host', maxPlayers: 3, status: 'Open',
          revision: 1, players: [], aiConfiguration: null,
        },
        gameSnapshot: snapshot, currentPlayerId: 'member', busy: false, errorMessage: '',
        connectionStatus: 'connected', api, token: 'member-token',
      },
    });
    const action = sampleProjection.availableActions[0]!;
    const exit = sampleProjection.availableExits[0]!;
    await wrapper.get('[data-testid="scenario-action-' + action.actionId + '"]').trigger('click');
    await flushPromises();
    expect(api.searchInvestigation).toHaveBeenCalledExactlyOnceWith('room-42', 'member-token', {
      expectedGameRevision: 9, characterId: 'own-character', actionId: action.actionId,
    });
    await wrapper.setProps({ gameSnapshot: { ...snapshot, revision: 10 } });
    await wrapper.get('[data-testid="scenario-exit-' + exit.exitId + '"]').trigger('click');
    await flushPromises();
    expect(api.travelInvestigation).toHaveBeenCalledExactlyOnceWith('room-42', 'member-token', {
      expectedGameRevision: 10, characterId: 'own-character', exitId: exit.exitId,
    });
    expect(wrapper.find('[data-testid="investigation-panel"]').exists()).toBe(false);
    wrapper.unmount();
  });
  it('loads the room catalog, pins through the lobby selector, and refreshes the member view', async () => {
    const fetcher = vi.fn<typeof fetch>()
      .mockResolvedValueOnce(Response.json({ catalog: [sampleSummary], pinned: null }))
      .mockResolvedValueOnce(Response.json(sampleSummary))
      .mockResolvedValueOnce(Response.json({ catalog: [sampleSummary], pinned: sampleSummary }));
    const api = new RoomsApi(new ApiClient(fetcher));
    const wrapper = mount(RoomScenarioSetup, {
      props: { api, roomId: 'room-42', token: 'room-session', isHost: true, busy: false },
    });
    await flushPromises();
    const select = '[data-testid="scenario-select-btn-demo-story-v1"]';
    await wrapper.get(select).trigger('click');
    await flushPromises();
    expect(wrapper.get(select).attributes()).toHaveProperty('disabled');
    expect(wrapper.get(select).text()).toBe('当前已选定');
    expect(fetcher.mock.calls.map(([path]) => path)).toEqual([
      '/api/rooms/room-42/scenarios',
      '/api/rooms/room-42/scenarios/pin',
      '/api/rooms/room-42/scenarios',
    ]);
    await wrapper.setProps({ isHost: false });
    expect(wrapper.find(select).exists()).toBe(false);
    expect(wrapper.find('[data-testid="scenario-host-import"]').exists()).toBe(false);
    wrapper.unmount();
  });
  it('posts unchanged raw JSON and selects only the exact reference with room bearer auth', async () => {
    const fetcher = vi.fn<typeof fetch>()
      .mockResolvedValueOnce(Response.json(samplePreview))
      .mockResolvedValueOnce(Response.json(samplePreview))
      .mockResolvedValueOnce(Response.json(sampleSummary));
    const api = new RoomsApi(new ApiClient(fetcher));
    const adapter = api.scenarioAdapter('room-42', 'room-session');
    const raw = '{ "schemaVersion": 1, "schemaVersion": 1 }';

    await adapter.previewImport(raw);
    await adapter.importScenario(raw);
    await adapter.selectScenario({ ...sampleSummary.ref, extra: 'ignore' } as typeof sampleSummary.ref);
    for (const [index, command] of ['preview', 'import', 'pin'].entries()) {
      expect(fetcher.mock.calls[index]?.[0]).toBe('/api/rooms/room-42/scenarios/' + command);
      const sent = fetcher.mock.calls[index]?.[1];
      expect(sent?.headers).toMatchObject({ Authorization: 'Bearer room-session', 'Content-Type': 'application/json' });
      expect(sent?.body).toBe(index === 2 ? JSON.stringify(sampleSummary.ref) : raw);
    }
  });

  it('renders fixed text for known scenario errors without exposing server messages', async () => {
    const fetcher = vi.fn<typeof fetch>().mockResolvedValueOnce(Response.json(
      { code: 'duplicate_property', message: 'server-authored secret' }, { status: 400 },
    ));
    const api = new RoomsApi(new ApiClient(fetcher));
    const result = await api.scenarioAdapter('room-42', 'room-session').previewImport('{}').catch((error: unknown) => error);
    expect(result).toMatchObject({ serverCode: 'duplicate_property' });
    expect(formatScenarioErrorMessage(result)).toContain('重复键名');
    expect(formatScenarioErrorMessage(result)).not.toContain('server-authored secret');
  });
});

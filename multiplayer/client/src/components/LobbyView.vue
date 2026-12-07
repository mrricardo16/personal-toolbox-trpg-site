<script setup lang="ts">
import { displayLabel } from '../i18n/zhCN';
import { computed, onBeforeUnmount, ref, toRefs, useId, watch } from 'vue';
import {
  MAX_NARRATIVE_ACTION_BYTES,
  type AiNarrativeSafeStatus,
  type NarrativeBatchState,
  type NarrativeViewSnapshot,
} from '../contracts/narrative';
import type { GameSnapshot, InvestigationActionSnapshot, InvestigationExitSnapshot, PlayerSnapshot, RoomSnapshot, StartCombatRequest } from '../contracts/rooms';
import type { RoomConnectionStatus } from '../realtime/roomConnection';
import { RoomsApi } from '../api/rooms';
import AiNarrativePanel from './AiNarrativePanel.vue';
import HostAiConfigPanel from './HostAiConfigPanel.vue';
import HostCheckpointPanel from './HostCheckpointPanel.vue';
import RoomCharacterSetup from './RoomCharacterSetup.vue';
import RoomScenarioSetup from './RoomScenarioSetup.vue';
import ScenarioSceneView from '../scenario/ScenarioSceneView.vue';
import { ApiRequestError, safeApiMessage } from '../api/client';
import {
  isValidNarrativeView,
  measureNarrativeActionBytes,
  shouldAcceptNarrativeView,
} from '../state/narrativeSnapshot';

const props = defineProps<{
  room: RoomSnapshot;
  gameSnapshot: GameSnapshot | null;
  currentPlayerId: string;
  busy: boolean;
  errorMessage: string;
  connectionStatus: RoomConnectionStatus;
  api: RoomsApi;
  token: string;
  narrativeRefreshKey?: number;
}>();
const { room, gameSnapshot, currentPlayerId, api, token } = toRefs(props);

const emit = defineEmits<{
  ready: [];
  leave: [];
  snapshot: [snapshot: RoomSnapshot];
  gameSnapshot: [snapshot: GameSnapshot];
}>();

const DEFAULT_INVESTIGATOR_CHECK_VALUES: Readonly<Record<string, number>> = {
  spotHidden: 60,
  dex: 60,
  fighting_brawl: 50,
  dodge: 30,
  str: 55,
  siz: 55,
};

const gameBusy = ref(false);
const gameError = ref('');
const selectedTargetParticipantId = ref('');
const combatEncounters = ref<Array<{ encounterId: string; label: string }>>([]);
const selectedEncounterId = ref('');
const selectedInvestigatorIds = ref<string[]>([]);
const pendingStartRequest = ref<StartCombatRequest | null>(null);

watch(
  () => `${room.value.roomId}|${room.value.hostPlayerId === currentPlayerId.value}|${gameSnapshot.value ? 'ready' : 'waiting'}|${gameSnapshot.value?.combat?.active ? 'active' : 'inactive'}`,
  async (key) => {
    const [roomId, host, ready, active] = key.split('|');
    if (host !== 'true' || ready !== 'ready' || active === 'active') return;
    combatEncounters.value = [];
    selectedEncounterId.value = '';
    selectedInvestigatorIds.value = [];
    try {
      combatEncounters.value = await api.value.getCombatEncounters(roomId, token.value);
    } catch (error) {
      gameError.value = safeApiMessage(error);
    }
  },
  { immediate: true },
);

function playerLabel(player: PlayerSnapshot): string {
  return player.isHost ? `${player.nickname} · 房主` : player.nickname;
}

function isOwnCharacter(character: GameSnapshot['characters'][number], currentPlayerId: string): boolean {
  return character.ownerPlayerId === currentPlayerId;
}

function toggleInvestigator(characterId: string, selected: boolean): void {
  if (selected) {
    if (!selectedInvestigatorIds.value.includes(characterId) && selectedInvestigatorIds.value.length < 15) {
      selectedInvestigatorIds.value = [...selectedInvestigatorIds.value, characterId];
    }
    return;
  }

  selectedInvestigatorIds.value = selectedInvestigatorIds.value.filter((id) => id !== characterId);
}

function investigatorOwnerLabel(characterId: string): string {
  const character = gameSnapshot.value?.characters.find((entry) => entry.characterId === characterId);
  return room.value.players.find((player) => player.playerId === character?.ownerPlayerId)?.nickname ?? '未知玩家';
}

function startCombat(): Promise<void> {
  let request = pendingStartRequest.value;
  if (!request) {
    if (!gameSnapshot.value || !selectedEncounterId.value || selectedInvestigatorIds.value.length === 0) {
      return Promise.resolve();
    }

    request = {
      expectedGameRevision: gameSnapshot.value.revision,
      requestId: crypto.randomUUID(),
      encounterId: selectedEncounterId.value,
      characterIds: [...selectedInvestigatorIds.value],
    };
    pendingStartRequest.value = request;
  }

  gameBusy.value = true;
  gameError.value = '';
  return api.value.startCombat(room.value.roomId, token.value, request)
    .then((snapshot) => {
      pendingStartRequest.value = null;
      emit('gameSnapshot', snapshot);
    })
    .catch(async (error: unknown) => {
      if (error instanceof ApiRequestError && error.status === 409 && error.serverCode === 'stale_game_revision') {
        pendingStartRequest.value = null;
        try {
          emit('gameSnapshot', await api.value.getGame(room.value.roomId, token.value));
          gameError.value = '游戏状态已变化，请查看当前状态后重新选择。';
        } catch (refreshError) {
          gameError.value = safeApiMessage(refreshError);
        }
      } else if (error instanceof ApiRequestError && error.status === 410) {
        pendingStartRequest.value = null;
        try {
          emit('gameSnapshot', await api.value.getGame(room.value.roomId, token.value));
          gameError.value = '战斗启动恢复已过期，请查看当前游戏状态。';
        } catch (refreshError) {
          gameError.value = safeApiMessage(refreshError);
        }
      } else {
        if (error instanceof ApiRequestError && (
          [400, 401, 403, 404, 409, 410].includes(error.status)
          || (error.status === 500 && error.serverCode === 'combat_consistency_failure')
        )) {
          pendingStartRequest.value = null;
        }
        gameError.value = safeApiMessage(error);
      }
    })
    .finally(() => {
      gameBusy.value = false;
    });
}

function combatParticipantLabel(snapshot: GameSnapshot, participantId: string | null): string {
  const participant = snapshot.combat?.participants.find((entry) => entry.participantId === participantId);
  return participant ? (participant.side === 'opponent' ? displayLabel(participant.label) : participant.label) : '—';
}

function combatOutcomeLabel(endReason?: string | null): string {
  switch (endReason) {
    case 'investigators_defeated':
      return '调查员战败';
    case 'opposition_defeated':
      return '敌方战败';
    case 'combat_ended_before_resolution':
      return '战斗在结算前结束';
    default:
      return '战斗结束';
  }
}

async function initializeGame(props: { room: RoomSnapshot; api: RoomsApi; token: string }): Promise<void> {
  gameBusy.value = true;
  gameError.value = '';
  try {
    const snapshot = await props.api.initializeGame(props.room.roomId, props.token, {
      characters: props.room.players.map((player) => ({
        playerId: player.playerId,
        name: `${player.nickname} 的调查员`,
        checkValues: { ...DEFAULT_INVESTIGATOR_CHECK_VALUES },
        health: { currentHp: 12, maxHp: 12, con: 60 },
      })),
    });
    emit('gameSnapshot', snapshot);
  } catch (error) {
    gameError.value = safeApiMessage(error);
  } finally {
    gameBusy.value = false;
  }
}

async function resolveCheck(
  props: { room: RoomSnapshot; api: RoomsApi; token: string },
  characterId: string,
  checkKey: string,
): Promise<void> {
  gameBusy.value = true;
  gameError.value = '';
  try {
    const result = await props.api.resolveCheck(props.room.roomId, props.token, { characterId, checkKey });
    emit('gameSnapshot', result.snapshot);
  } catch (error) {
    gameError.value = safeApiMessage(error);
  } finally {
    gameBusy.value = false;
  }
}

async function searchInvestigation(
  props: { room: RoomSnapshot; api: RoomsApi; token: string },
  snapshot: GameSnapshot,
  action: Pick<InvestigationActionSnapshot, 'characterId' | 'actionId'>,
): Promise<void> {
  gameBusy.value = true;
  gameError.value = '';
  try {
    emit('gameSnapshot', await props.api.searchInvestigation(props.room.roomId, props.token, {
      expectedGameRevision: snapshot.revision,
      characterId: action.characterId,
      actionId: action.actionId,
    }));
  } catch (error) {
    const shouldRefresh =
      (error instanceof ApiRequestError && (
        (error.status === 409 && error.serverCode === 'stale_game_revision')
        || error.status === 0
        || error.status >= 500
      ))
      || !(error instanceof ApiRequestError);
    if (shouldRefresh) {
      try {
        emit('gameSnapshot', await props.api.getGame(props.room.roomId, props.token));
        gameError.value = error instanceof ApiRequestError && error.serverCode === 'stale_game_revision'
          ? '游戏状态已变化，请查看当前状态后重新选择。'
          : '无法确认调查结果，已刷新游戏状态。';
      } catch (refreshError) {
        gameError.value = safeApiMessage(refreshError);
      }
    } else if (error instanceof ApiRequestError && error.serverCode === 'investigation_already_attempted') {
      gameError.value = '已进行过本次调查。';
    } else if (error instanceof ApiRequestError && error.serverCode === 'investigation_capacity_reached') {
      gameError.value = '调查次数已达上限。';
    } else {
      gameError.value = safeApiMessage(error);
    }
  } finally {
    gameBusy.value = false;
  }
}

function attemptScenarioAction(snapshot: GameSnapshot, actionId: string): void {
  const characterId = ownCharacter.value?.characterId;
  if (gameBusy.value || !characterId || !snapshot.scenario?.availableActions.some((action) => action.actionId === actionId)) return;
  void searchInvestigation({ room: room.value, api: api.value, token: token.value }, snapshot, { characterId, actionId });
}

function useScenarioExit(snapshot: GameSnapshot, exitId: string): void {
  const characterId = ownCharacter.value?.characterId;
  if (gameBusy.value || !characterId || !snapshot.scenario?.availableExits.some((exit) => exit.exitId === exitId)) return;
  void travelInvestigation({ room: room.value, api: api.value, token: token.value }, snapshot, { characterId, exitId });
}

async function travelInvestigation(
  props: { room: RoomSnapshot; api: RoomsApi; token: string },
  snapshot: GameSnapshot,
  exit: Pick<InvestigationExitSnapshot, 'characterId' | 'exitId'>,
): Promise<void> {
  gameBusy.value = true;
  gameError.value = '';
  try {
    emit('gameSnapshot', await props.api.travelInvestigation(props.room.roomId, props.token, {
      expectedGameRevision: snapshot.revision,
      characterId: exit.characterId,
      exitId: exit.exitId,
    }));
  } catch (error) {
    const shouldRefresh =
      (error instanceof ApiRequestError && (
        (error.status === 409 && error.serverCode === 'stale_game_revision')
        || (error.status === 409 && error.serverCode === 'investigation_state_conflict')
        || error.status === 0
        || error.status >= 500
      ))
      || !(error instanceof ApiRequestError);
    if (shouldRefresh) {
      try {
        emit('gameSnapshot', await props.api.getGame(props.room.roomId, props.token));
        gameError.value = error instanceof ApiRequestError && (
          error.serverCode === 'stale_game_revision'
          || error.serverCode === 'investigation_state_conflict'
        )
          ? '游戏状态已变化，请查看当前状态后重新选择。'
          : '无法确认场景切换，已刷新游戏状态。';
      } catch (refreshError) {
        gameError.value = safeApiMessage(refreshError);
      }
    } else {
      gameError.value = safeApiMessage(error);
    }
  } finally {
    gameBusy.value = false;
  }
}

async function submitCombatIntent(
  props: { room: RoomSnapshot; api: RoomsApi; token: string },
  submit: () => Promise<GameSnapshot>,
): Promise<void> {
  gameBusy.value = true;
  gameError.value = '';
  try {
    emit('gameSnapshot', await submit());
  } catch (error) {
    if (error instanceof ApiRequestError && error.status === 409 && error.serverCode === 'stale_game_revision') {
      try {
        emit('gameSnapshot', await props.api.getGame(props.room.roomId, props.token));
        gameError.value = '战斗状态已变化，请重新选择';
      } catch (refreshError) {
        gameError.value = safeApiMessage(refreshError);
      }
    } else {
      gameError.value = safeApiMessage(error);
    }
  } finally {
    gameBusy.value = false;
  }
}

function meleeAttack(props: { room: RoomSnapshot; api: RoomsApi; token: string }, snapshot: GameSnapshot): Promise<void> {
  if (!snapshot.combat?.active) return Promise.resolve();
  const actions = snapshot.combat.viewerActions;
  if (!actions?.actorCharacterId || !actions.eligibleTargetParticipantIds.includes(selectedTargetParticipantId.value)) return Promise.resolve();
  return submitCombatIntent(props, () => props.api.meleeAttack(props.room.roomId, props.token, {
    expectedGameRevision: snapshot.revision,
    actorCharacterId: actions.actorCharacterId as string,
    targetParticipantId: selectedTargetParticipantId.value,
  }));
}

function passCombatTurn(props: { room: RoomSnapshot; api: RoomsApi; token: string }, snapshot: GameSnapshot): Promise<void> {
  if (!snapshot.combat?.active) return Promise.resolve();
  const actorCharacterId = snapshot.combat.viewerActions?.actorCharacterId;
  if (!actorCharacterId) return Promise.resolve();
  return submitCombatIntent(props, () => props.api.passCombatTurn(props.room.roomId, props.token, { expectedGameRevision: snapshot.revision, actorCharacterId }));
}

function respondToCombat(props: { room: RoomSnapshot; api: RoomsApi; token: string }, snapshot: GameSnapshot, response: 'dodge' | 'fight_back'): Promise<void> {
  if (!snapshot.combat?.active) return Promise.resolve();
  const exchangeId = snapshot.combat.viewerActions?.pendingResponse?.exchangeId;
  if (!exchangeId) return Promise.resolve();
  return submitCombatIntent(props, () => props.api.respondToCombat(props.room.roomId, props.token, { expectedGameRevision: snapshot.revision, exchangeId, response }));
}

type NarrativeErrorKind =
  | 'invalid_intent'
  | 'stale_revision'
  | 'not_eligible'
  | 'already_submitted'
  | 'busy'
  | 'uncertain_declare'
  | 'uncertain_generate'
  | 'read_failed'
  | 'request_failed';

const narrativeWorkspaceHeadingId = useId();
const narrativePublicNoteId = useId();
const narrativeBytesId = useId();
const narrativeLimitErrorId = useId();
const narrativeSubmitHintId = useId();

const narrativeView = ref<NarrativeViewSnapshot | null>(null);
const narrativeBusy = ref(false);
const narrativeSubmitting = ref(false);
const narrativeGenerating = ref(false);
const narrativeRefreshing = ref(false);
const narrativeError = ref('');
const narrativeErrorKind = ref<NarrativeErrorKind | null>(null);
const narrativePanelStatus = ref<AiNarrativeSafeStatus | null>(null);
const narrativeActionText = ref('');

let narrativeUnmounted = false;
let narrativeGeneration = 0;
let narrativeRequestOrder = 0;
let narrativeLastAppliedOrder = 0;
let narrativeRefreshPromise: Promise<boolean> | null = null;
let narrativeRefreshGeneration = 0;
let narrativeRefreshQueued = false;
let narrativePreserveStatusOnRefresh = false;
let narrativeRecoveredGameRevision = 0;

const isHost = computed(() => room.value.hostPlayerId === currentPlayerId.value);
const ownCharacter = computed(() =>
  gameSnapshot.value?.characters.find((character) => character.ownerPlayerId === currentPlayerId.value) ?? null,
);
const narrativeSceneLabel = computed<string | null>(() => {
  const scenarioTitle = gameSnapshot.value?.scenario?.currentScene.title?.trim();
  if (scenarioTitle) {
    return scenarioTitle;
  }
  const investigationScene = gameSnapshot.value?.investigation?.sceneLabel?.trim();
  if (investigationScene) {
    return investigationScene;
  }
  return null;
});
const narrativeActionByteCount = computed(() => measureNarrativeActionBytes(narrativeActionText.value));
const isNarrativeActionOverLimit = computed(() => narrativeActionByteCount.value > MAX_NARRATIVE_ACTION_BYTES);
const isNarrativeActionNearLimit = computed(() =>
  narrativeActionByteCount.value >= Math.floor(MAX_NARRATIVE_ACTION_BYTES * 0.85)
  && !isNarrativeActionOverLimit.value,
);
const isNarrativeActionTrimmedEmpty = computed(() => narrativeActionText.value.trim().length === 0);
const isNarrativePanelBusy = computed(() =>
  narrativeGenerating.value || narrativeView.value?.batch.state === 'generating',
);
const canSubmitNarrativeAction = computed(() =>
  narrativeView.value !== null
  && narrativeView.value.batch.canSubmit
  && ownCharacter.value !== null
  && !narrativeBusy.value
  && !isNarrativeActionTrimmedEmpty.value
  && !isNarrativeActionOverLimit.value,
);
const canHostGenerateNarrative = computed(() =>
  isHost.value
  && narrativeView.value !== null
  && narrativeView.value.batch.canGenerate
  && !narrativeBusy.value,
);
const narrativeSubmitHint = computed<string | null>(() => {
  if (!narrativeView.value || !ownCharacter.value || narrativeView.value.batch.canSubmit || isNarrativePanelBusy.value) {
    return null;
  }
  if (narrativeView.value.batch.hasSubmitted) {
    return isHost.value
      ? '你的角色已提交本轮公开行动；本轮不可重复提交，全员就绪后可由你在下方发起生成。'
      : '你的角色已提交本轮公开行动；本轮不可重复提交，请等待房主发起 AI 守秘人叙事生成。';
  }
  if (gameSnapshot.value?.combat?.active) {
    return '当前战斗进行中，战斗结束后才能提交公开叙事行动。';
  }
  return '服务端当前暂未开放本轮公开行动提交，请留意房间状态或点击同步按钮查看最新状态。';
});
const narrativeActionDescribedBy = computed<string>(() => {
  const ids = [narrativePublicNoteId, narrativeBytesId];
  if (isNarrativeActionOverLimit.value) {
    ids.push(narrativeLimitErrorId);
  }
  if (narrativeSubmitHint.value) {
    ids.push(narrativeSubmitHintId);
  }
  return ids.join(' ');
});
const narrativeErrorGuidance = computed<string | null>(() => {
  switch (narrativeErrorKind.value) {
    case 'invalid_intent':
      return '请确认公开行动非空且不超过 1024 个 UTF-8 字节后重新提交。';
    case 'stale_revision':
      return '服务端已推进到更新的游戏版本，系统已同步最新状态且不会自动重放原请求；请确认局势后重新操作。';
    case 'not_eligible':
      return '可能原因包括战斗进行中、角色状态受限或当前批次未开放提交；请先确认上方角色与房间状态。';
    case 'already_submitted':
      return isHost.value
        ? '本轮每个角色仅可提交一次公开行动；若准备就绪，可直接点击下方「生成守秘人叙事」。'
        : '本轮每个角色仅可提交一次公开行动，请等待房主触发 AI 守秘人生成叙事。';
    case 'busy':
      return '已有叙事请求正在服务端处理中，请稍候并同步最新状态后再尝试。';
    case 'uncertain_declare':
      return '系统已重新读取批次状态且未自动重发；若上方已显示「你的本轮行动已记录」，无需重复提交。';
    case 'uncertain_generate':
      return isHost.value
        ? '系统已刷新最新叙事记录且未自动重试；若时间线未出现新条目且按钮可用，可手动再次发起生成。'
        : '系统已刷新最新叙事记录，请查看左侧时间线或等待房主再次发起生成。';
    case 'read_failed':
      return '可点击「同步状态」手动重新读取叙事与批次状态，界面不会在后台自动轮询。';
    case 'request_failed':
      return '请求未能完成且不会自动重试，可先点击「同步状态」确认服务端最新状态后再重试。';
    default:
      return null;
  }
});
const narrativeWorkflowSteps = computed<readonly { key: string; label: string; state: 'done' | 'active' | 'pending' }[]>(() => {
  const view = narrativeView.value;
  if (!view) {
    return [
      { key: 'declare', label: '1. 提交公开行动', state: 'pending' },
      { key: 'generate', label: '2. 房主发起生成', state: 'pending' },
      { key: 'result', label: '3. 守秘人公开回应', state: 'pending' },
    ];
  }
  const generating = isNarrativePanelBusy.value;
  const hasDeclarations = view.batch.declarationCount > 0;
  const hasHistory = view.history.sequence > 0;
  return [
    {
      key: 'declare',
      label: '1. 提交公开行动',
      state: generating || hasDeclarations ? 'done' : 'active',
    },
    {
      key: 'generate',
      label: '2. 房主发起生成',
      state: generating ? 'done' : (view.batch.state === 'collecting' && hasDeclarations ? 'active' : 'pending'),
    },
    {
      key: 'result',
      label: '3. 守秘人公开回应',
      state: generating ? 'active' : (hasHistory && view.batch.state === 'idle' ? 'done' : 'pending'),
    },
  ];
});

function narrativeBatchStateLabel(state: NarrativeBatchState): string {
  switch (state) {
    case 'idle':
      return '空闲';
    case 'collecting':
      return '正在收集公开行动';
    case 'generating':
      return '正在生成叙事';
  }
}

function isGameInitializedForRoom(): boolean {
  return gameSnapshot.value !== null && gameSnapshot.value.roomId === room.value.roomId;
}

function isCurrentNarrativeContext(
  expectedGeneration: number,
  expectedRoomId: string,
  expectedToken: string,
): boolean {
  return !narrativeUnmounted
    && expectedGeneration === narrativeGeneration
    && room.value.roomId === expectedRoomId
    && token.value === expectedToken
    && isGameInitializedForRoom();
}

function clearNarrativeState(clearDraft: boolean): void {
  narrativeGeneration += 1;
  narrativeRequestOrder = 0;
  narrativeLastAppliedOrder = 0;
  narrativeRefreshQueued = false;
  narrativePreserveStatusOnRefresh = false;
  narrativeRecoveredGameRevision = 0;
  narrativeView.value = null;
  narrativeBusy.value = false;
  narrativeSubmitting.value = false;
  narrativeGenerating.value = false;
  narrativeRefreshing.value = false;
  narrativeError.value = '';
  narrativeErrorKind.value = null;
  narrativePanelStatus.value = null;
  if (clearDraft) {
    narrativeActionText.value = '';
  }
}

function applyAuthorizedNarrativeView(
  view: NarrativeViewSnapshot,
  expectedRoomId: string,
  order: number,
): boolean {
  if (order < narrativeLastAppliedOrder) {
    return false;
  }

  if (!shouldAcceptNarrativeView(narrativeView.value, view, expectedRoomId)) {
    return false;
  }

  narrativeView.value = view;
  narrativeLastAppliedOrder = order;
  return true;
}

function applySafeNarrativeError(
  error: unknown,
  operation: 'read' | 'declare' | 'generate',
  refreshedAfterFailure = false,
): void {
  if (error instanceof ApiRequestError) {
    switch (error.serverCode) {
      case 'narrative_invalid_intent':
        narrativePanelStatus.value = null;
        narrativeError.value = '公开行动无效，请检查输入后重试。';
        narrativeErrorKind.value = 'invalid_intent';
        return;
      case 'narrative_stale_revision':
      case 'stale_game_revision':
        narrativePanelStatus.value = 'stale';
        narrativeError.value = '游戏状态已变化，请确认后重试。';
        narrativeErrorKind.value = 'stale_revision';
        return;
      case 'narrative_not_eligible':
        narrativePanelStatus.value = null;
        narrativeError.value = '当前不满足叙事行动条件。';
        narrativeErrorKind.value = 'not_eligible';
        return;
      case 'narrative_already_submitted':
        narrativePanelStatus.value = null;
        narrativeError.value = '你的角色已提交本轮行动。';
        narrativeErrorKind.value = 'already_submitted';
        return;
      case 'narrative_busy':
        narrativePanelStatus.value = null;
        narrativeError.value = '已有叙事请求正在进行。';
        narrativeErrorKind.value = 'busy';
        return;
      case 'narrative_unavailable':
        narrativePanelStatus.value = 'unavailable';
        narrativeError.value = '';
        narrativeErrorKind.value = null;
        return;
      case 'narrative_rejected':
        narrativePanelStatus.value = 'rejected';
        narrativeError.value = '';
        narrativeErrorKind.value = null;
        return;
      case 'narrative_failed':
        narrativePanelStatus.value = 'failed';
        narrativeError.value = '';
        narrativeErrorKind.value = null;
        return;
    }
  }

  if (refreshedAfterFailure) {
    narrativePanelStatus.value = operation === 'generate' ? 'failed' : null;
    narrativeError.value = operation === 'generate'
      ? '无法确认叙事请求结果，已刷新叙事状态。'
      : '无法确认行动提交结果，已刷新叙事状态。';
    narrativeErrorKind.value = operation === 'generate' ? 'uncertain_generate' : 'uncertain_declare';
    return;
  }

  narrativePanelStatus.value = operation === 'generate' ? 'failed' : null;
  narrativeError.value = safeApiMessage(error);
  narrativeErrorKind.value = operation === 'read' ? 'read_failed' : 'request_failed';
}

function requestNarrativeRefresh(options?: { preserveStatus?: boolean }): Promise<boolean> {
  if (narrativeUnmounted || !isGameInitializedForRoom() || typeof api.value.getNarrative !== 'function') {
    return Promise.resolve(false);
  }

  if (options?.preserveStatus) {
    narrativePreserveStatusOnRefresh = true;
  }

  const myGen = narrativeGeneration;
  if (narrativeRefreshPromise !== null && narrativeRefreshGeneration === myGen) {
    narrativeRefreshQueued = true;
    return narrativeRefreshPromise;
  }

  narrativeRefreshGeneration = myGen;
  narrativeRefreshing.value = true;
  let run: Promise<boolean> | null = null;
  run = (async (): Promise<boolean> => {
    let lastAttemptSucceeded = false;
    try {
      let shouldRun = true;
      while (shouldRun) {
        shouldRun = false;
        narrativeRefreshQueued = false;

        const targetRoomId = room.value.roomId;
        const targetToken = token.value;
        const targetApi = api.value;
        if (
          !isCurrentNarrativeContext(myGen, targetRoomId, targetToken)
          || typeof targetApi.getNarrative !== 'function'
        ) {
          return false;
        }

        const myOrder = ++narrativeRequestOrder;
        try {
          const view = await targetApi.getNarrative(targetRoomId, targetToken);
          if (!isCurrentNarrativeContext(myGen, targetRoomId, targetToken)) {
            return false;
          }

          applyAuthorizedNarrativeView(view, targetRoomId, myOrder);
          lastAttemptSucceeded = true;
          if (narrativePreserveStatusOnRefresh) {
            narrativePreserveStatusOnRefresh = false;
          } else {
            narrativeError.value = '';
            narrativeErrorKind.value = null;
            narrativePanelStatus.value = null;
          }
        } catch (error) {
          if (!isCurrentNarrativeContext(myGen, targetRoomId, targetToken)) {
            return false;
          }

          lastAttemptSucceeded = false;
          narrativePreserveStatusOnRefresh = false;
          applySafeNarrativeError(error, 'read', false);
        }

        if (
          narrativeRefreshQueued
          && !narrativeUnmounted
          && myGen === narrativeGeneration
          && isGameInitializedForRoom()
        ) {
          shouldRun = true;
        }
      }
      return lastAttemptSucceeded;
    } finally {
      if (run !== null && narrativeRefreshPromise === run) {
        narrativeRefreshPromise = null;
        if (!narrativeUnmounted && myGen === narrativeGeneration) {
          narrativeRefreshing.value = false;
        }
      }
    }
  })();

  narrativeRefreshPromise = run;
  return run;
}

function triggerManualNarrativeRefresh(): void {
  if (narrativeBusy.value || narrativeRefreshing.value || !isGameInitializedForRoom()) {
    return;
  }
  void requestNarrativeRefresh();
}

function handleNarrativeInputKeydown(event: KeyboardEvent): void {
  if (event.isComposing) {
    return;
  }
  if ((event.ctrlKey || event.metaKey) && event.key === 'Enter') {
    event.preventDefault();
    if (canSubmitNarrativeAction.value) {
      void submitNarrativeAction();
    }
  }
}

async function handleNarrativeMutationError(
  error: unknown,
  operation: 'declare' | 'generate',
  targetApi: RoomsApi,
  targetRoomId: string,
  targetToken: string,
  myGen: number,
): Promise<void> {
  const isStale = error instanceof ApiRequestError
    && (error.serverCode === 'narrative_stale_revision' || error.serverCode === 'stale_game_revision');
  const isTransportOrServer =
    (error instanceof ApiRequestError && (error.status === 0 || error.status >= 500))
    || !(error instanceof ApiRequestError);

  if (!isStale && !isTransportOrServer) {
    applySafeNarrativeError(error, operation, false);
    return;
  }

  applySafeNarrativeError(error, operation, true);

  const refreshedNarrative = await requestNarrativeRefresh({ preserveStatus: true });
  if (!isCurrentNarrativeContext(myGen, targetRoomId, targetToken)) {
    return;
  }

  if (isStale && typeof targetApi.getGame === 'function') {
    const currentGameRev = gameSnapshot.value?.revision ?? 0;
    const reportedRev = error instanceof ApiRequestError ? error.currentGameRevision : undefined;
    const refreshedNarrativeRev = narrativeView.value?.gameRevision ?? 0;
    const needsGameRefresh = reportedRev !== undefined
      ? reportedRev > currentGameRev || refreshedNarrativeRev > currentGameRev
      : !refreshedNarrative || refreshedNarrativeRev > currentGameRev;

    if (needsGameRefresh) {
      try {
        const freshGame = await targetApi.getGame(targetRoomId, targetToken);
        if (!isCurrentNarrativeContext(myGen, targetRoomId, targetToken)) {
          return;
        }
        if (refreshedNarrative && narrativeView.value?.gameRevision === freshGame.revision) {
          narrativeRecoveredGameRevision = freshGame.revision;
        }
        emit('gameSnapshot', freshGame);
      } catch (refreshError) {
        if (!isCurrentNarrativeContext(myGen, targetRoomId, targetToken)) {
          return;
        }
        narrativeError.value = safeApiMessage(refreshError);
        narrativeErrorKind.value = 'read_failed';
      }
    }
  }
}

async function submitNarrativeAction(): Promise<void> {
  if (narrativeBusy.value || !isGameInitializedForRoom()) {
    return;
  }

  const currentView = narrativeView.value;
  const character = ownCharacter.value;
  if (!currentView || !currentView.batch.canSubmit || !character) {
    return;
  }

  const rawText = narrativeActionText.value;
  const trimmedText = rawText.trim();
  if (!trimmedText) {
    narrativeError.value = '请先输入公开行动。';
    narrativeErrorKind.value = 'invalid_intent';
    return;
  }

  if (measureNarrativeActionBytes(rawText) > MAX_NARRATIVE_ACTION_BYTES) {
    narrativeError.value = '公开行动不能超过 1024 个 UTF-8 字节。';
    narrativeErrorKind.value = 'invalid_intent';
    return;
  }

  const targetRoomId = room.value.roomId;
  const targetToken = token.value;
  const targetApi = api.value;
  if (typeof targetApi.declareNarrativeAction !== 'function') {
    return;
  }

  const myGen = narrativeGeneration;
  const myOrder = ++narrativeRequestOrder;
  narrativeBusy.value = true;
  narrativeSubmitting.value = true;
  narrativeError.value = '';
  narrativeErrorKind.value = null;
  narrativePanelStatus.value = null;

  try {
    const updated = await targetApi.declareNarrativeAction(targetRoomId, targetToken, {
      expectedGameRevision: currentView.gameRevision,
      characterId: character.characterId,
      actionText: trimmedText,
    });
    if (!isCurrentNarrativeContext(myGen, targetRoomId, targetToken)) {
      return;
    }

    if (isValidNarrativeView(updated) && updated.roomId === targetRoomId) {
      applyAuthorizedNarrativeView(updated, targetRoomId, myOrder);
      narrativeActionText.value = '';
      narrativeError.value = '';
      narrativeErrorKind.value = null;
      narrativePanelStatus.value = null;
    }
  } catch (error) {
    if (!isCurrentNarrativeContext(myGen, targetRoomId, targetToken)) {
      return;
    }
    await handleNarrativeMutationError(error, 'declare', targetApi, targetRoomId, targetToken, myGen);
  } finally {
    if (!narrativeUnmounted && myGen === narrativeGeneration) {
      narrativeBusy.value = false;
      narrativeSubmitting.value = false;
    }
  }
}

async function triggerHostGenerateNarrative(): Promise<void> {
  if (narrativeBusy.value || !isHost.value || !isGameInitializedForRoom()) {
    return;
  }

  const currentView = narrativeView.value;
  if (!currentView || !currentView.batch.canGenerate) {
    return;
  }

  const targetRoomId = room.value.roomId;
  const targetToken = token.value;
  const targetApi = api.value;
  if (typeof targetApi.generateNarrative !== 'function') {
    return;
  }

  const myGen = narrativeGeneration;
  const myOrder = ++narrativeRequestOrder;
  narrativeBusy.value = true;
  narrativeGenerating.value = true;
  narrativeError.value = '';
  narrativeErrorKind.value = null;
  narrativePanelStatus.value = null;

  try {
    const updated = await targetApi.generateNarrative(targetRoomId, targetToken, {
      expectedGameRevision: currentView.gameRevision,
    });
    if (!isCurrentNarrativeContext(myGen, targetRoomId, targetToken)) {
      return;
    }

    if (isValidNarrativeView(updated) && updated.roomId === targetRoomId) {
      applyAuthorizedNarrativeView(updated, targetRoomId, myOrder);
      narrativeError.value = '';
      narrativeErrorKind.value = null;
      narrativePanelStatus.value = null;
    }
  } catch (error) {
    if (!isCurrentNarrativeContext(myGen, targetRoomId, targetToken)) {
      return;
    }
    await handleNarrativeMutationError(error, 'generate', targetApi, targetRoomId, targetToken, myGen);
  } finally {
    if (!narrativeUnmounted && myGen === narrativeGeneration) {
      narrativeBusy.value = false;
      narrativeGenerating.value = false;
    }
  }
}

watch(
  () => [
    room.value.roomId,
    token.value,
    isGameInitializedForRoom(),
    room.value.revision,
    gameSnapshot.value?.revision ?? 0,
    props.connectionStatus === 'connected',
    props.narrativeRefreshKey ?? 0,
  ] as const,
  (next, prev) => {
    const [nextRoomId, nextToken, nextInitialized, nextRoomRev, nextGameRev, nextConnected, nextKey] = next;
    const prevRoomId = prev?.[0];
    const prevToken = prev?.[1];
    const prevInitialized = prev?.[2];
    const prevRoomRev = prev?.[3];
    const prevGameRev = prev?.[4];
    const prevConnected = prev?.[5];
    const prevKey = prev?.[6];

    const roomChanged = prev !== undefined && nextRoomId !== prevRoomId;
    const tokenChanged = prev !== undefined && nextToken !== prevToken;
    const initializedChanged = prev !== undefined && nextInitialized !== prevInitialized;

    if (roomChanged || tokenChanged || !nextInitialized) {
      clearNarrativeState(roomChanged || !nextInitialized);
    }

    if (!nextInitialized) {
      return;
    }

    if (prev === undefined) {
      void requestNarrativeRefresh();
      return;
    }

    const reconnected = !prevConnected && nextConnected;
    const onlyRecoveredGameRevChanged =
      !roomChanged
      && !tokenChanged
      && !initializedChanged
      && nextRoomRev === prevRoomRev
      && !reconnected
      && nextKey === prevKey
      && nextGameRev !== prevGameRev
      && narrativeRecoveredGameRevision > 0
      && nextGameRev === narrativeRecoveredGameRevision;

    if (onlyRecoveredGameRevChanged) {
      narrativeRecoveredGameRevision = 0;
      return;
    }

    narrativeRecoveredGameRevision = 0;

    const shouldRefresh =
      roomChanged
      || tokenChanged
      || initializedChanged
      || nextRoomRev !== prevRoomRev
      || nextGameRev !== prevGameRev
      || reconnected
      || nextKey !== prevKey;

    if (shouldRefresh) {
      void requestNarrativeRefresh();
    }
  },
  { immediate: true },
);

onBeforeUnmount(() => {
  narrativeUnmounted = true;
  clearNarrativeState(true);
});
</script>

<template>
  <main class="lobby-shell">
    <header class="lobby-header">
      <div><p class="eyebrow">跑团大厅</p><h1>{{ room.inviteCode }}</h1><p class="room-id">{{ room.roomId }}</p></div>
      <div class="header-meta"><span class="status-pill"><span class="signal-dot" :class="{ reconnecting: connectionStatus !== 'connected' }" /> {{ displayLabel(connectionStatus) }}</span><span>房间版本 {{ room.revision }}</span></div>
    </header>

    <section class="lobby-grid">
      <div class="card roster-card">
        <div class="section-heading"><div><p class="card-kicker">玩家列表</p><h2>{{ room.players.length }} / {{ room.maxPlayers }} 人</h2></div><span class="revision-stamp">服务端状态</span></div>
        <ul class="player-list">
          <li v-for="player in room.players" :key="player.playerId" :class="{ current: player.playerId === currentPlayerId }">
            <span class="avatar">{{ player.nickname.slice(0, 1).toUpperCase() }}</span>
            <span class="player-name">{{ playerLabel(player) }}<small v-if="player.playerId === currentPlayerId">你</small></span>
            <span class="player-state" :class="{ ready: player.isReady }">{{ player.isReady ? '已准备' : '未准备' }} · {{ player.isConnected ? '在线' : '离线' }}</span>
          </li>
        </ul>
      </div>

      <aside class="card control-card">
        <p class="card-kicker">房间操作</p>
        <h2>准备开始跑团</h2>
        <p class="muted-copy">房间状态由服务端统一更新和同步。</p>
        <button class="primary-button" :disabled="busy" type="button" @click="emit('ready')">切换准备状态 <span>↗</span></button>
        <button class="quiet-button" :disabled="busy" type="button" @click="emit('leave')">{{ room.hostPlayerId === currentPlayerId ? '关闭房间' : '退出房间' }}</button>
        <p v-if="errorMessage" class="error-banner" role="alert">{{ errorMessage }}</p>
      </aside>
    </section>
    <HostAiConfigPanel
      v-if="room.hostPlayerId === currentPlayerId"
      :api="api"
      :room-id="room.roomId"
      :token="token"
      :configuration="room.aiConfiguration"
      @snapshot="emit('snapshot', $event)"
    />
    <HostCheckpointPanel
      v-if="room.hostPlayerId === currentPlayerId && gameSnapshot?.roomId === room.roomId
        && typeof api.getCheckpoint === 'function' && typeof api.saveCheckpoint === 'function'"
      :api="api"
      :room-id="room.roomId"
      :token="token"
    />

    <section class="card game-card">
      <div class="section-heading"><div><p class="card-kicker">角色与检定</p><h2>共享游戏状态</h2></div><span v-if="gameSnapshot" class="revision-stamp">游戏版本 {{ gameSnapshot.revision }}</span></div>
      <template v-if="gameSnapshot">
        <ul class="character-list">
          <li v-for="character in gameSnapshot.characters" :key="character.characterId" :class="{ current: isOwnCharacter(character, currentPlayerId) }">
            <div class="character-heading"><strong>{{ character.name }}</strong><span>{{ isOwnCharacter(character, currentPlayerId) ? '你的角色' : '其他角色' }}</span></div>
            <p v-if="character.health" class="character-health" data-testid="character-health">生命值 {{ character.health.currentHp }} / {{ character.health.maxHp }}<span v-if="character.health.majorWound"> · 重伤</span><span v-if="character.health.unconscious"> · 昏迷</span><span v-if="character.health.dying"> · 濒死</span><span v-if="character.health.dead"> · 死亡</span><span v-if="character.health.stabilized"> · 伤势稳定</span></p>
            <p v-else class="muted-copy character-note">生命值详情仅角色所属玩家可见。</p>
            <div v-if="isOwnCharacter(character, currentPlayerId)" class="check-list">
              <button v-for="(_target, checkKey) in character.checkValues" :key="checkKey" class="secondary-button check-button" :data-testid="`check-${checkKey}`" :disabled="gameBusy" type="button" @click="resolveCheck({ room, api, token }, character.characterId, checkKey)">
                检定 {{ displayLabel(checkKey) }} · {{ _target }} <span>→</span>
              </button>
            </div>
            <p v-else class="muted-copy character-note">其他玩家需在自己的界面执行检定。</p>
          </li>
        </ul>
        <section
          v-if="room.hostPlayerId === currentPlayerId && (!gameSnapshot.combat?.active || pendingStartRequest)"
          class="combat-start"
          data-testid="combat-start-panel"
        >
          <template v-if="pendingStartRequest">
            <p class="card-kicker">战斗启动恢复</p>
            <p class="muted-copy">重试同一请求以确认结果。</p>
            <button
              class="primary-button"
              data-testid="combat-start-retry"
              :disabled="gameBusy"
              type="button"
              @click="startCombat"
            >重试启动</button>
          </template>
          <template v-else>
            <p class="card-kicker">开始战斗</p>
            <label for="combat-encounter">遭遇</label>
            <select id="combat-encounter" v-model="selectedEncounterId" data-testid="combat-encounter" :disabled="gameBusy || combatEncounters.length === 0">
              <option disabled value="">选择遭遇</option>
              <option v-for="encounter in combatEncounters" :key="encounter.encounterId" :value="encounter.encounterId">{{ displayLabel(encounter.label) }}</option>
            </select>
            <fieldset :disabled="gameBusy || !selectedEncounterId">
              <legend>调查员</legend>
              <label v-for="character in gameSnapshot.characters" :key="character.characterId" class="investigator-choice">
                <input
                  type="checkbox"
                  :data-testid="`select-investigator-${character.characterId}`"
                  :checked="selectedInvestigatorIds.includes(character.characterId)"
                  :disabled="(!selectedInvestigatorIds.includes(character.characterId) && selectedInvestigatorIds.length >= 15) || character.health?.dead"
                  @change="toggleInvestigator(character.characterId, ($event.target as HTMLInputElement).checked)"
                >
                {{ character.name }} · {{ investigatorOwnerLabel(character.characterId) }}
              </label>
            </fieldset>
            <button
              class="primary-button"
              data-testid="combat-start"
              :disabled="gameBusy || !selectedEncounterId || selectedInvestigatorIds.length === 0"
              type="button"
              @click="startCombat"
            >开始战斗</button>
          </template>
        </section>
        <p v-if="gameSnapshot.lastCheck" class="last-check" data-testid="last-check">最近检定：{{ displayLabel(gameSnapshot.lastCheck.checkKey) }} · {{ displayLabel(gameSnapshot.lastCheck.successLevel) }} · {{ gameSnapshot.lastCheck.passed ? '成功' : '失败' }} · 骰点 {{ gameSnapshot.lastCheck.roll }}</p>
        <ScenarioSceneView
          v-if="gameSnapshot.scenario"
          :projection="gameSnapshot.scenario"
          :busy="busy || gameBusy"
          @attempt-action="attemptScenarioAction(gameSnapshot, $event)"
          @travel-exit="useScenarioExit(gameSnapshot, $event)"
        />
        <section v-else-if="gameSnapshot.investigation" class="investigation-panel" data-testid="investigation-panel">
          <p class="card-kicker">调查 · {{ gameSnapshot.investigation.sceneLabel ?? gameSnapshot.investigation.sceneId }}</p>
          <div v-if="gameSnapshot.investigation.availableActions.length > 0" class="investigation-actions" data-testid="investigation-actions">
            <button
              v-for="action in gameSnapshot.investigation.availableActions"
              :key="`${action.characterId}:${action.actionId}`"
              class="secondary-button"
              :data-testid="`investigation-action-${action.actionId}`"
              :disabled="gameBusy"
              type="button"
              @click="searchInvestigation({ room, api, token }, gameSnapshot, action)"
            >
              {{ displayLabel(action.label) }} <span>→</span>
            </button>
          </div>
          <div v-if="(gameSnapshot.investigation.availableExits?.length ?? 0) > 0" class="investigation-exits" data-testid="investigation-exits">
            <button
              v-for="exit in gameSnapshot.investigation.availableExits"
              :key="`${exit.characterId}:${exit.exitId}`"
              class="secondary-button"
              :data-testid="`investigation-exit-${exit.exitId}`"
              :disabled="gameBusy"
              type="button"
              @click="travelInvestigation({ room, api, token }, gameSnapshot, exit)"
            >
              {{ displayLabel(exit.label) }} <span>→</span>
            </button>
          </div>
          <p v-if="gameSnapshot.investigation.lastAttempt" class="investigation-attempt" data-testid="investigation-attempt">
            私人调查（{{ gameSnapshot.investigation.lastAttempt.actionLabel ?? gameSnapshot.investigation.lastAttempt.actionId }}）：{{ displayLabel(gameSnapshot.investigation.lastAttempt.checkKey) }} · {{ displayLabel(gameSnapshot.investigation.lastAttempt.successLevel) }} · {{ gameSnapshot.investigation.lastAttempt.passed ? '成功' : '失败' }} · 骰点 {{ gameSnapshot.investigation.lastAttempt.roll }}
          </p>
          <ul v-if="gameSnapshot.investigation.discoveredClues.length > 0" class="clue-list" data-testid="investigation-clues">
            <li v-for="clue in gameSnapshot.investigation.discoveredClues" :key="clue.clueId" :data-testid="`investigation-clue-${clue.clueId}`">
              <strong>{{ clue.title }}</strong>：{{ clue.text }}
            </li>
          </ul>
          <p v-else class="muted-copy" data-testid="investigation-no-clues">尚未发现私人线索。</p>
        </section>
        <section v-if="gameSnapshot.combat" class="combat-status" data-testid="combat-status">
          <p class="card-kicker">战斗 · {{ gameSnapshot.combat.active ? '进行中' : '已结束' }}</p>
          <p v-if="!gameSnapshot.combat.active" data-testid="combat-outcome">{{ combatOutcomeLabel(gameSnapshot.combat.endReason) }}</p>
          <p>回合 {{ gameSnapshot.combat.round }}</p>
          <p v-if="gameSnapshot.combat.active">当前行动者 {{ combatParticipantLabel(gameSnapshot, gameSnapshot.combat.currentActorParticipantId) }}</p>
          <p>行动顺序 {{ gameSnapshot.combat.participants.map((participant) => participant.side === 'opponent' ? displayLabel(participant.label) : participant.label).join(' → ') }}</p>
          <p v-if="gameSnapshot.combat.lastExchange">最近对抗 {{ displayLabel(gameSnapshot.combat.lastExchange.outcome) }} · {{ combatParticipantLabel(gameSnapshot, gameSnapshot.combat.lastExchange.winnerParticipantId) }} · {{ gameSnapshot.combat.lastExchange.dispositionPending ? '待结算' : '已完成' }}</p>
          <p v-if="gameSnapshot.combat.active && gameSnapshot.combat.pending">等待 {{ displayLabel(gameSnapshot.combat.pending.role) }} · {{ displayLabel(gameSnapshot.combat.pending.status) }}</p>
          <p v-if="gameSnapshot.combat.lastDamage" data-testid="last-damage">最近伤害 {{ combatParticipantLabel(gameSnapshot, gameSnapshot.combat.lastDamage.ownerParticipantId) }} → {{ combatParticipantLabel(gameSnapshot, gameSnapshot.combat.lastDamage.targetParticipantId) }} · {{ displayLabel(gameSnapshot.combat.lastDamage.outcome) }} · 净伤害 {{ gameSnapshot.combat.lastDamage.netDamage }} · {{ gameSnapshot.combat.lastDamage.targetDefeated ? '已击败' : '仍可行动' }}</p>
          <select v-if="gameSnapshot.combat.active && gameSnapshot.combat.viewerActions?.canMeleeAttack" v-model="selectedTargetParticipantId" data-testid="combat-target" :disabled="gameBusy">
            <option disabled value="">选择目标</option>
            <option v-for="participantId in gameSnapshot.combat.viewerActions.eligibleTargetParticipantIds" :key="participantId" :value="participantId">{{ combatParticipantLabel(gameSnapshot, participantId) }}</option>
          </select>
          <button v-if="gameSnapshot.combat.active && gameSnapshot.combat.viewerActions?.canMeleeAttack" class="secondary-button" data-testid="combat-attack" :disabled="gameBusy || !gameSnapshot.combat.viewerActions.eligibleTargetParticipantIds.includes(selectedTargetParticipantId)" type="button" @click="meleeAttack({ room, api, token }, gameSnapshot)">攻击</button>
          <button v-if="gameSnapshot.combat.active && gameSnapshot.combat.viewerActions?.canPass" class="secondary-button" data-testid="combat-pass" :disabled="gameBusy" type="button" @click="passCombatTurn({ room, api, token }, gameSnapshot)">跳过</button>
          <template v-if="gameSnapshot.combat.active">
            <button v-for="response in gameSnapshot.combat.viewerActions?.pendingResponse?.availableResponses ?? []" :key="response" class="secondary-button" :data-testid="`combat-response-${response}`" :disabled="gameBusy" type="button" @click="respondToCombat({ room, api, token }, gameSnapshot, response)">{{ response === 'dodge' ? '闪避' : '反击' }}</button>
          </template>
        </section>
      </template>
      <template v-else>
        <RoomScenarioSetup
          v-if="typeof api.getScenarioCatalog === 'function' && typeof api.scenarioAdapter === 'function'"
          :key="room.roomId + ':' + currentPlayerId"
          :room-id="room.roomId" :token="token" :api="api"
          :is-host="room.hostPlayerId === currentPlayerId" :busy="busy || gameBusy"
        />
        <RoomCharacterSetup
          v-if="typeof api.getCharacterSheets === 'function'"
          :key="room.roomId + ':' + currentPlayerId"
          :room="room" :token="token" :current-player-id="currentPlayerId"
          :api="api" :busy="busy || gameBusy"
          @initialized="emit('gameSnapshot', $event)"
          @demo="initializeGame({ room, api, token })"
        />
        <template v-else>
          <p class="muted-copy">玩家加入后，房主可以初始化本局角色。</p>
          <button v-if="room.hostPlayerId === currentPlayerId" class="primary-button" :disabled="busy || gameBusy" type="button" @click="initializeGame({ room, api, token })">初始化游戏 <span>→</span></button>
          <p v-else class="muted-copy">等待房主初始化游戏。</p>
        </template>
      </template>
      <p v-if="gameError" class="error-banner" role="alert">{{ gameError }}</p>
    </section>

    <section
      v-if="gameSnapshot && gameSnapshot.roomId === room.roomId"
      class="narrative-workspace"
      :aria-labelledby="narrativeWorkspaceHeadingId"
      data-testid="narrative-workspace"
    >
      <div class="card narrative-boundary-banner" data-testid="narrative-boundary-banner">
        <div class="narrative-boundary-top">
          <div>
            <p class="card-kicker">公开叙事工作区 · 信息边界</p>
            <h2 :id="narrativeWorkspaceHeadingId" class="narrative-workspace-title">
              AI 守秘人互动台
            </h2>
          </div>
          <div class="narrative-context-chips">
            <span class="narrative-context-chip" data-testid="narrative-context-revision">
              游戏版本 {{ narrativeView?.gameRevision ?? gameSnapshot.revision }}
            </span>
            <span
              v-if="narrativeSceneLabel"
              class="narrative-context-chip"
              data-testid="narrative-context-scene"
            >
              当前场景：{{ narrativeSceneLabel }}
            </span>
            <span class="narrative-context-chip is-actor" data-testid="narrative-context-actor">
              {{ ownCharacter ? `行动角色：${ownCharacter.name}` : '当前身份：无调查员角色' }}
            </span>
          </div>
        </div>
        <p class="narrative-boundary-copy">
          本区域仅展示<strong>全员可见的公开叙事</strong>与<strong>公开行动批次</strong>；上方角色生命值、个人检定与私密线索均属于<strong>仅你可见的私密信息</strong>，不会自动发送给 AI 守秘人。
        </p>
      </div>

      <div class="narrative-workspace-grid">
        <AiNarrativePanel
          :snapshot="narrativeView?.history ?? null"
          :busy="isNarrativePanelBusy"
          :status="narrativePanelStatus"
          :is-host="isHost"
        />

        <section
          class="card narrative-controls-card"
          :aria-busy="narrativeBusy || narrativeRefreshing ? 'true' : 'false'"
          data-testid="narrative-batch-panel"
        >
          <div class="section-heading narrative-controls-heading">
            <div>
              <p class="card-kicker">玩家行动 · 公开批次</p>
              <h2>公开叙事行动</h2>
            </div>
            <div class="narrative-controls-header-actions">
              <span
                v-if="narrativeView"
                class="narrative-batch-state-pill"
                :class="`state-${narrativeView.batch.state}`"
                data-testid="narrative-batch-state"
              >
                {{ narrativeBatchStateLabel(narrativeView.batch.state) }}
              </span>
              <button
                class="inline-toggle-button narrative-refresh-button"
                data-testid="narrative-refresh-button"
                type="button"
                :disabled="narrativeBusy || narrativeRefreshing"
                @click="triggerManualNarrativeRefresh"
              >
                {{ narrativeRefreshing ? '同步中…' : '同步状态' }}
              </button>
            </div>
          </div>

          <p
            v-if="!narrativeView && narrativeRefreshing"
            class="muted-copy narrative-loading"
            role="status"
            aria-live="polite"
            data-testid="narrative-loading"
          >
            正在同步公开叙事与行动批次状态……
          </p>

          <template v-if="narrativeView">
            <ol
              class="narrative-workflow-steps"
              aria-label="公开叙事流程阶段"
              data-testid="narrative-workflow-steps"
            >
              <li
                v-for="step in narrativeWorkflowSteps"
                :key="step.key"
                class="narrative-workflow-step"
                :class="`is-${step.state}`"
              >
                {{ step.label }}
              </li>
            </ol>

            <div class="narrative-batch-meta">
              <span data-testid="narrative-batch-count">
                {{ narrativeView.batch.declarationCount }} 人已提交
              </span>
              <span
                v-if="narrativeView.batch.baseRevision > 0"
                class="narrative-batch-revision"
                data-testid="narrative-batch-revision"
              >
                批次基准版本 {{ narrativeView.batch.baseRevision }}
              </span>
              <span
                v-if="narrativeView.batch.hasSubmitted"
                class="narrative-submitted-badge"
                data-testid="narrative-batch-submitted"
              >
                你的本轮行动已记录。
              </span>
            </div>

            <div
              v-if="ownCharacter"
              class="narrative-actor-summary"
              data-testid="narrative-actor-summary"
            >
              <span class="narrative-actor-tag">你的行动主体</span>
              <strong>{{ ownCharacter.name }}</strong>
              <span class="narrative-actor-state">
                <template v-if="isNarrativePanelBusy">等待 AI 守秘人完成本轮回应</template>
                <template v-else-if="narrativeView.batch.hasSubmitted">本轮已提交</template>
                <template v-else-if="narrativeView.batch.canSubmit">可提交本轮公开行动</template>
                <template v-else>当前暂不可提交</template>
              </span>
            </div>

            <form
              v-if="ownCharacter"
              class="narrative-form"
              data-testid="narrative-declare-form"
              @submit.prevent="submitNarrativeAction"
            >
              <label for="narrative-action-input">
                {{ ownCharacter.name }} 的公开行动
                <span class="label-note">公开叙事输入</span>
              </label>
              <p
                :id="narrativePublicNoteId"
                class="narrative-public-note"
              >
                行动将作为公开叙事输入发送给 AI 守秘人。其他玩家可以看到提交人数和生成的叙事，但不会直接看到原始行动列表。请勿输入想要保密的线索。
              </p>
              <textarea
                id="narrative-action-input"
                v-model="narrativeActionText"
                class="narrative-textarea"
                data-testid="narrative-action-input"
                rows="4"
                :disabled="narrativeBusy || !narrativeView.batch.canSubmit"
                :aria-describedby="narrativeActionDescribedBy"
                :aria-invalid="isNarrativeActionOverLimit ? 'true' : 'false'"
                placeholder="描述你的调查员准备执行的公开行动……"
                @keydown="handleNarrativeInputKeydown"
              />
              <div class="narrative-input-footer">
                <span class="narrative-shortcut-hint" data-testid="narrative-shortcut-hint">
                  Ctrl+Enter / ⌘+Enter 提交 · Enter 换行
                </span>
                <p
                  :id="narrativeBytesId"
                  class="narrative-byte-counter"
                  :class="{ over: isNarrativeActionOverLimit, near: isNarrativeActionNearLimit }"
                  :aria-live="isNarrativeActionOverLimit || isNarrativeActionNearLimit ? 'polite' : 'off'"
                  data-testid="narrative-action-bytes"
                >
                  {{ narrativeActionByteCount }} / {{ MAX_NARRATIVE_ACTION_BYTES }} UTF-8 字节
                </p>
              </div>
              <p
                v-if="isNarrativeActionOverLimit"
                :id="narrativeLimitErrorId"
                class="error-banner"
                role="alert"
                data-testid="narrative-action-limit-error"
              >
                公开行动不能超过 1024 个 UTF-8 字节。
              </p>
              <p
                v-if="narrativeSubmitHint"
                :id="narrativeSubmitHintId"
                class="narrative-inline-hint"
                data-testid="narrative-submit-hint"
              >
                {{ narrativeSubmitHint }}
              </p>
              <button
                class="secondary-button narrative-submit-button"
                data-testid="narrative-declare-submit"
                type="submit"
                :disabled="!canSubmitNarrativeAction"
              >
                {{ narrativeSubmitting ? '正在提交公开行动……' : '提交公开行动' }} <span>→</span>
              </button>
            </form>

            <p
              v-else
              class="muted-copy narrative-no-character"
              data-testid="narrative-no-character"
            >
              只有拥有调查员角色的玩家可以提交公开行动。
            </p>

            <p
              v-if="isNarrativePanelBusy"
              class="narrative-generating-hint"
              role="status"
              aria-live="polite"
              data-testid="narrative-generating-hint"
            >
              <template v-if="isHost">叙事生成请求正在进行，请等待服务端完成返回；无需重复点击。</template>
              <template v-else>房主已发起 AI 守秘人叙事生成，请等待本轮公开回应完成。</template>
            </p>

            <div v-if="isHost" class="narrative-host-controls" data-testid="narrative-host-controls">
              <p class="narrative-host-kicker">房主权威控制</p>
              <p
                v-if="!narrativeView.batch.canGenerate && narrativeView.batch.state !== 'generating'"
                class="muted-copy narrative-generate-hint"
                data-testid="narrative-generate-hint"
              >
                <template v-if="gameSnapshot.combat?.active">战斗进行中，暂不可生成叙事。</template>
                <template v-else-if="!room.aiConfiguration?.credentialPresent">请在上方房主 AI 配置中设置 API 密钥，以启用叙事。</template>
                <template v-else-if="narrativeView.batch.declarationCount === 0">至少需要一名玩家提交公开行动才能生成叙事。</template>
                <template v-else>当前无法生成叙事，请检查房间状态与 AI 配置。</template>
              </p>
              <button
                class="primary-button narrative-generate-button"
                data-testid="narrative-generate-button"
                type="button"
                :disabled="!canHostGenerateNarrative"
                @click="triggerHostGenerateNarrative"
              >
                {{ narrativeGenerating ? '正在生成守秘人叙事……' : '生成守秘人叙事' }} <span>↗</span>
              </button>
            </div>

            <p
              v-else-if="!isNarrativePanelBusy && narrativeView.batch.state === 'collecting' && narrativeView.batch.declarationCount > 0"
              class="narrative-inline-hint"
              data-testid="narrative-host-authority-note"
            >
              当前已有 {{ narrativeView.batch.declarationCount }} 人提交公开行动，仅房主可发起 AI 守秘人生成本轮叙事。
            </p>
          </template>

          <div v-if="narrativeError" class="narrative-error-box">
            <p
              class="error-banner narrative-error-main"
              role="alert"
              data-testid="narrative-error"
            >
              {{ narrativeError }}
            </p>
            <p
              v-if="narrativeErrorGuidance"
              class="narrative-retry-guidance"
              data-testid="narrative-retry-guidance"
            >
              {{ narrativeErrorGuidance }}
            </p>
          </div>
        </section>
      </div>
    </section>
  </main>
</template>

<style scoped>
.narrative-workspace {
  margin-top: 24px;
}

.narrative-boundary-banner {
  padding: 18px clamp(18px, 3vw, 28px);
  border-color: #c5d7d2;
  background: linear-gradient(135deg, #f3f8f6 0%, #fffdf8 72%);
}

.narrative-boundary-top {
  display: flex;
  flex-wrap: wrap;
  align-items: flex-start;
  justify-content: space-between;
  gap: 12px 18px;
}

.narrative-workspace-title {
  margin: 0;
  font-size: 22px;
}

.narrative-context-chips {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.narrative-context-chip {
  display: inline-flex;
  align-items: center;
  border: 1px solid var(--line, #d6d5c9);
  border-radius: 999px;
  padding: 4px 10px;
  background: #fffefa;
  color: var(--muted, #647174);
  font-size: 12px;
  font-weight: 600;
}

.narrative-context-chip.is-actor {
  border-color: #b9d3cd;
  background: #edf5f1;
  color: var(--blue-dark, #16545b);
}

.narrative-boundary-copy {
  margin: 12px 0 0;
  color: var(--ink, #202b2d);
  font-size: 13px;
  line-height: 1.6;
}

.narrative-workspace-grid {
  display: grid;
  grid-template-columns: minmax(0, 1.45fr) minmax(320px, 1fr);
  align-items: start;
  gap: 20px;
  margin-top: 18px;
}

.narrative-controls-card {
  position: sticky;
  top: 20px;
  margin-top: 0;
  padding: clamp(20px, 3.5vw, 30px);
}

.narrative-controls-heading {
  flex-wrap: wrap;
  gap: 12px;
}

.narrative-controls-header-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.narrative-batch-state-pill {
  display: inline-flex;
  align-items: center;
  border-radius: 999px;
  padding: 4px 10px;
  background: #eef1ec;
  color: var(--muted, #647174);
  font-size: 12px;
  font-weight: 700;
}

.narrative-batch-state-pill.state-collecting {
  background: #f8eadc;
  color: #8c4a1d;
}

.narrative-batch-state-pill.state-generating {
  background: #e8f0ed;
  color: var(--blue-dark, #16545b);
}

.narrative-refresh-button {
  min-height: 36px;
  padding: 0 10px;
  font-size: 12px;
}

.narrative-loading {
  margin: 16px 0 0;
  font-size: 14px;
}

.narrative-workflow-steps {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 8px;
  margin: 16px 0 0;
  padding: 0;
  list-style: none;
}

.narrative-workflow-step {
  border: 1px solid var(--line, #d6d5c9);
  border-radius: 8px;
  padding: 7px 8px;
  background: #faf7f0;
  color: var(--muted, #647174);
  font-size: 12px;
  font-weight: 600;
  text-align: center;
  line-height: 1.35;
}

.narrative-workflow-step.is-active {
  border-color: var(--blue, #1f6f78);
  background: #e8f0ed;
  color: var(--blue-dark, #16545b);
}

.narrative-workflow-step.is-done {
  border-color: #b7d6c4;
  background: #e7f2ea;
  color: #216443;
}

.narrative-batch-meta {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 8px 12px;
  margin-top: 14px;
  color: var(--muted, #647174);
  font: 600 12px/1.3 "SFMono-Regular", Consolas, monospace;
}

.narrative-batch-revision {
  color: var(--muted, #647174);
}

.narrative-submitted-badge {
  color: var(--green, #2d855e);
}

.narrative-actor-summary {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px 10px;
  margin-top: 14px;
  border: 1px solid #d5e2dd;
  border-radius: 9px;
  padding: 10px 12px;
  background: #f4f9f7;
  font-size: 13px;
}

.narrative-actor-tag {
  border-radius: 6px;
  padding: 2px 7px;
  background: #dcece7;
  color: var(--blue-dark, #16545b);
  font-size: 11px;
  font-weight: 700;
}

.narrative-actor-state {
  margin-left: auto;
  color: var(--muted, #647174);
  font-size: 12px;
}

.narrative-public-note {
  margin: 0 0 10px;
  border-left: 3px solid var(--blue, #1f6f78);
  border-radius: 4px;
  padding: 8px 10px;
  background: #f5f8f7;
  color: var(--muted, #647174);
  font-size: 12px;
  line-height: 1.55;
}

.narrative-textarea {
  width: 100%;
  min-height: 104px;
  border: 1px solid var(--line, #d6d5c9);
  border-radius: 8px;
  padding: 12px 14px;
  color: var(--ink, #202b2d);
  background: #fffefa;
  font: inherit;
  line-height: 1.6;
  resize: vertical;
}

.narrative-textarea:disabled {
  background: #f3f1ea;
  color: var(--muted, #647174);
  cursor: not-allowed;
}

.narrative-textarea[aria-invalid="true"] {
  border-color: var(--red, #a33f3f);
  background: #fff7f5;
}

.narrative-textarea:focus-visible {
  outline: 3px solid #f0a267;
  outline-offset: 3px;
}

.narrative-input-footer {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 6px 12px;
  margin-top: 8px;
}

.narrative-shortcut-hint {
  color: var(--muted, #647174);
  font-size: 11px;
}

.narrative-byte-counter {
  margin: 0;
  color: var(--muted, #647174);
  font: 600 11px/1.2 "SFMono-Regular", Consolas, monospace;
  text-align: right;
}

.narrative-byte-counter.near {
  color: #9e5320;
}

.narrative-byte-counter.over {
  color: var(--red, #a33f3f);
}

.narrative-inline-hint {
  margin: 12px 0 0;
  border-left: 3px solid var(--line, #d6d5c9);
  border-radius: 4px;
  padding: 8px 10px;
  background: #faf7f0;
  color: var(--muted, #647174);
  font-size: 13px;
  line-height: 1.55;
}

.narrative-generating-hint {
  margin: 14px 0 0;
  border-left: 4px solid var(--blue, #1f6f78);
  border-radius: 4px;
  padding: 10px 12px;
  background: #e8f0ed;
  color: var(--blue-dark, #16545b);
  font-size: 13px;
  line-height: 1.55;
}

.narrative-no-character {
  margin: 16px 0 0;
  font-size: 14px;
}

.narrative-submit-button {
  margin-top: 14px;
}

.narrative-host-controls {
  margin-top: 18px;
  padding-top: 16px;
  border-top: 1px solid var(--line, #d6d5c9);
}

.narrative-host-kicker {
  margin: 0 0 8px;
  color: var(--blue, #1f6f78);
  font: 700 11px/1.2 "SFMono-Regular", Consolas, monospace;
  letter-spacing: 0.12em;
}

.narrative-generate-hint {
  margin: 0 0 12px;
  font-size: 13px;
  line-height: 1.55;
}

.narrative-generate-button {
  margin-top: 0;
}

.narrative-submit-button:disabled,
.narrative-generate-button:disabled,
.narrative-refresh-button:disabled {
  cursor: not-allowed;
}

.narrative-error-box {
  margin-top: 16px;
}

.narrative-error-main {
  margin-top: 0;
}

.narrative-retry-guidance {
  margin: 8px 0 0;
  border-left: 3px solid var(--orange, #ef8952);
  border-radius: 4px;
  padding: 8px 10px;
  background: #fbf3eb;
  color: var(--ink, #202b2d);
  font-size: 13px;
  line-height: 1.55;
}

@media (max-width: 920px) {
  .narrative-workspace-grid {
    grid-template-columns: 1fr;
  }

  .narrative-controls-card {
    position: static;
  }
}

@media (max-width: 600px) {
  .narrative-workflow-steps {
    grid-template-columns: 1fr;
  }

  .narrative-actor-state {
    margin-left: 0;
    width: 100%;
  }

  .narrative-refresh-button {
    min-height: 44px;
    padding: 0 12px;
  }
}
</style>

<script setup lang="ts">
import { computed, onBeforeUnmount, ref, toRefs, watch } from 'vue';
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
  return player.isHost ? `${player.nickname} · HOST` : player.nickname;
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
  return room.value.players.find((player) => player.playerId === character?.ownerPlayerId)?.nickname ?? 'Unknown player';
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
          gameError.value = 'Game changed; review the current state and choose again.';
        } catch (refreshError) {
          gameError.value = safeApiMessage(refreshError);
        }
      } else if (error instanceof ApiRequestError && error.status === 410) {
        pendingStartRequest.value = null;
        try {
          emit('gameSnapshot', await api.value.getGame(room.value.roomId, token.value));
          gameError.value = 'Start recovery expired; review the current game state.';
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
  return snapshot.combat?.participants.find((participant) => participant.participantId === participantId)?.label ?? '—';
}

function combatOutcomeLabel(endReason?: string | null): string {
  switch (endReason) {
    case 'investigators_defeated':
      return 'Investigators defeated';
    case 'opposition_defeated':
      return 'Opposition defeated';
    case 'combat_ended_before_resolution':
      return 'Combat ended before resolution';
    default:
      return 'Combat ended';
  }
}

async function initializeGame(props: { room: RoomSnapshot; api: RoomsApi; token: string }): Promise<void> {
  gameBusy.value = true;
  gameError.value = '';
  try {
    const snapshot = await props.api.initializeGame(props.room.roomId, props.token, {
      characters: props.room.players.map((player) => ({
        playerId: player.playerId,
        name: `${player.nickname} Character`,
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
  action: InvestigationActionSnapshot,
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
          ? 'Game changed; review the current state and choose again.'
          : 'Investigation result could not be confirmed; refreshed the current game state.';
      } catch (refreshError) {
        gameError.value = safeApiMessage(refreshError);
      }
    } else if (error instanceof ApiRequestError && error.serverCode === 'investigation_already_attempted') {
      gameError.value = 'Investigation already attempted.';
    } else if (error instanceof ApiRequestError && error.serverCode === 'investigation_capacity_reached') {
      gameError.value = 'Investigation attempt limit reached.';
    } else {
      gameError.value = safeApiMessage(error);
    }
  } finally {
    gameBusy.value = false;
  }
}

async function travelInvestigation(
  props: { room: RoomSnapshot; api: RoomsApi; token: string },
  snapshot: GameSnapshot,
  exit: InvestigationExitSnapshot,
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
          ? 'Game changed; review the current state and choose again.'
          : 'Scene transition could not be confirmed; refreshed the current game state.';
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
        gameError.value = 'Combat changed; choose again';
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

const narrativeView = ref<NarrativeViewSnapshot | null>(null);
const narrativeBusy = ref(false);
const narrativeGenerating = ref(false);
const narrativeError = ref('');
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
const narrativeActionByteCount = computed(() => measureNarrativeActionBytes(narrativeActionText.value));
const isNarrativeActionOverLimit = computed(() => narrativeActionByteCount.value > MAX_NARRATIVE_ACTION_BYTES);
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

function narrativeBatchStateLabel(state: NarrativeBatchState): string {
  switch (state) {
    case 'idle':
      return 'Idle';
    case 'collecting':
      return 'Collecting public actions';
    case 'generating':
      return 'Generating narration';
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
  narrativeGenerating.value = false;
  narrativeError.value = '';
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
        narrativeError.value = 'Public action was rejected as invalid. Check your text and try again.';
        return;
      case 'narrative_stale_revision':
      case 'stale_game_revision':
        narrativePanelStatus.value = 'stale';
        narrativeError.value = 'Game state changed; review the current state and try again.';
        return;
      case 'narrative_not_eligible':
        narrativePanelStatus.value = null;
        narrativeError.value = 'You are not currently eligible for this narration action.';
        return;
      case 'narrative_already_submitted':
        narrativePanelStatus.value = null;
        narrativeError.value = 'Your character has already submitted an action for the current batch.';
        return;
      case 'narrative_busy':
        narrativePanelStatus.value = null;
        narrativeError.value = 'A narration request is already in progress.';
        return;
      case 'narrative_unavailable':
        narrativePanelStatus.value = 'unavailable';
        narrativeError.value = '';
        return;
      case 'narrative_rejected':
        narrativePanelStatus.value = 'rejected';
        narrativeError.value = '';
        return;
      case 'narrative_failed':
        narrativePanelStatus.value = 'failed';
        narrativeError.value = '';
        return;
    }
  }

  if (refreshedAfterFailure) {
    narrativePanelStatus.value = operation === 'generate' ? 'failed' : null;
    narrativeError.value = operation === 'generate'
      ? 'Narration request could not be confirmed; refreshed the current narrative state.'
      : 'Action declaration could not be confirmed; refreshed the current narrative state.';
    return;
  }

  narrativePanelStatus.value = operation === 'generate' ? 'failed' : null;
  narrativeError.value = safeApiMessage(error);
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
      }
    }
  })();

  narrativeRefreshPromise = run;
  return run;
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
    narrativeError.value = 'Enter a public action before submitting.';
    return;
  }

  if (measureNarrativeActionBytes(rawText) > MAX_NARRATIVE_ACTION_BYTES) {
    narrativeError.value = 'Public action must be 1024 UTF-8 bytes or fewer.';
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
  narrativeError.value = '';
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
      <div><p class="eyebrow">ACTIVE LOBBY</p><h1>{{ room.inviteCode }}</h1><p class="room-id">{{ room.roomId }}</p></div>
      <div class="header-meta"><span class="status-pill"><span class="signal-dot" :class="{ reconnecting: connectionStatus !== 'connected' }" /> {{ connectionStatus }}</span><span>REV {{ room.revision }}</span></div>
    </header>

    <section class="lobby-grid">
      <div class="card roster-card">
        <div class="section-heading"><div><p class="card-kicker">ROOM ROSTER</p><h2>{{ room.players.length }} / {{ room.maxPlayers }} players</h2></div><span class="revision-stamp">SERVER SNAPSHOT</span></div>
        <ul class="player-list">
          <li v-for="player in room.players" :key="player.playerId" :class="{ current: player.playerId === currentPlayerId }">
            <span class="avatar">{{ player.nickname.slice(0, 1).toUpperCase() }}</span>
            <span class="player-name">{{ playerLabel(player) }}<small v-if="player.playerId === currentPlayerId">YOU</small></span>
            <span class="player-state" :class="{ ready: player.isReady }">{{ player.isReady ? 'READY' : 'WAITING' }} · {{ player.isConnected ? 'ONLINE' : 'OFFLINE' }}</span>
          </li>
        </ul>
      </div>

      <aside class="card control-card">
        <p class="card-kicker">TABLE CONTROL</p>
        <h2>Ready when you are.</h2>
        <p class="muted-copy">Lobby changes are accepted by the server and returned as a fresh snapshot.</p>
        <button class="primary-button" :disabled="busy" type="button" @click="emit('ready')">Toggle ready <span>↗</span></button>
        <button class="quiet-button" :disabled="busy" type="button" @click="emit('leave')">{{ room.hostPlayerId === currentPlayerId ? 'Close room' : 'Leave room' }}</button>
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

    <section class="card game-card">
      <div class="section-heading"><div><p class="card-kicker">CHECK GAMEPLAY</p><h2>Shared game state</h2></div><span v-if="gameSnapshot" class="revision-stamp">GAME REV {{ gameSnapshot.revision }}</span></div>
      <template v-if="gameSnapshot">
        <ul class="character-list">
          <li v-for="character in gameSnapshot.characters" :key="character.characterId" :class="{ current: isOwnCharacter(character, currentPlayerId) }">
            <div class="character-heading"><strong>{{ character.name }}</strong><span>{{ isOwnCharacter(character, currentPlayerId) ? 'YOUR CHARACTER' : 'OTHER CHARACTER' }}</span></div>
            <p v-if="character.health" class="character-health" data-testid="character-health">HP {{ character.health.currentHp }} / {{ character.health.maxHp }}<span v-if="character.health.majorWound"> · MAJOR WOUND</span><span v-if="character.health.unconscious"> · UNCONSCIOUS</span><span v-if="character.health.dying"> · DYING</span><span v-if="character.health.dead"> · DEAD</span><span v-if="character.health.stabilized"> · STABILIZED</span></p>
            <p v-else class="muted-copy character-note">Health details are private to the character owner.</p>
            <div v-if="isOwnCharacter(character, currentPlayerId)" class="check-list">
              <button v-for="(_target, checkKey) in character.checkValues" :key="checkKey" class="secondary-button check-button" :data-testid="`check-${checkKey}`" :disabled="gameBusy" type="button" @click="resolveCheck({ room, api, token }, character.characterId, checkKey)">
                Roll {{ checkKey }} · {{ _target }} <span>→</span>
              </button>
            </div>
            <p v-else class="muted-copy character-note">Other players' checks are resolved from their own views.</p>
          </li>
        </ul>
        <section
          v-if="room.hostPlayerId === currentPlayerId && (!gameSnapshot.combat?.active || pendingStartRequest)"
          class="combat-start"
          data-testid="combat-start-panel"
        >
          <template v-if="pendingStartRequest">
            <p class="card-kicker">START REQUEST RECOVERY</p>
            <p class="muted-copy">Retry the same request to confirm its result.</p>
            <button
              class="primary-button"
              data-testid="combat-start-retry"
              :disabled="gameBusy"
              type="button"
              @click="startCombat"
            >Retry Start</button>
          </template>
          <template v-else>
            <p class="card-kicker">START COMBAT</p>
            <label for="combat-encounter">Encounter</label>
            <select id="combat-encounter" v-model="selectedEncounterId" data-testid="combat-encounter" :disabled="gameBusy || combatEncounters.length === 0">
              <option disabled value="">Choose encounter</option>
              <option v-for="encounter in combatEncounters" :key="encounter.encounterId" :value="encounter.encounterId">{{ encounter.label }}</option>
            </select>
            <fieldset :disabled="gameBusy || !selectedEncounterId">
              <legend>Investigators</legend>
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
            >Start Combat</button>
          </template>
        </section>
        <p v-if="gameSnapshot.lastCheck" class="last-check" data-testid="last-check">Last check: {{ gameSnapshot.lastCheck.checkKey }} · {{ gameSnapshot.lastCheck.successLevel }} · {{ gameSnapshot.lastCheck.passed ? 'PASS' : 'FAIL' }} · roll {{ gameSnapshot.lastCheck.roll }}</p>
        <section v-if="gameSnapshot.investigation" class="investigation-panel" data-testid="investigation-panel">
          <p class="card-kicker">INVESTIGATION · {{ gameSnapshot.investigation.sceneId }}</p>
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
              {{ action.label }} <span>→</span>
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
              {{ exit.label }} <span>→</span>
            </button>
          </div>
          <p v-if="gameSnapshot.investigation.lastAttempt" class="investigation-attempt" data-testid="investigation-attempt">
            Private attempt ({{ gameSnapshot.investigation.lastAttempt.actionId }}): {{ gameSnapshot.investigation.lastAttempt.checkKey }} · {{ gameSnapshot.investigation.lastAttempt.successLevel }} · {{ gameSnapshot.investigation.lastAttempt.passed ? 'SUCCEEDED' : 'FAILED' }} · roll {{ gameSnapshot.investigation.lastAttempt.roll }}
          </p>
          <ul v-if="gameSnapshot.investigation.discoveredClues.length > 0" class="clue-list" data-testid="investigation-clues">
            <li v-for="clue in gameSnapshot.investigation.discoveredClues" :key="clue.clueId" :data-testid="`investigation-clue-${clue.clueId}`">
              <strong>{{ clue.title }}</strong>: {{ clue.text }}
            </li>
          </ul>
          <p v-else class="muted-copy" data-testid="investigation-no-clues">No private clues discovered yet.</p>
        </section>
        <section v-if="gameSnapshot.combat" class="combat-status" data-testid="combat-status">
          <p class="card-kicker">COMBAT {{ gameSnapshot.combat.active ? 'ACTIVE' : 'INACTIVE' }}</p>
          <p v-if="!gameSnapshot.combat.active" data-testid="combat-outcome">{{ combatOutcomeLabel(gameSnapshot.combat.endReason) }}</p>
          <p>ROUND {{ gameSnapshot.combat.round }}</p>
          <p v-if="gameSnapshot.combat.active">CURRENT {{ combatParticipantLabel(gameSnapshot, gameSnapshot.combat.currentActorParticipantId) }}</p>
          <p>ORDER {{ gameSnapshot.combat.participants.map((participant) => participant.label).join(' → ') }}</p>
          <p v-if="gameSnapshot.combat.lastExchange">LAST {{ gameSnapshot.combat.lastExchange.outcome }} · {{ combatParticipantLabel(gameSnapshot, gameSnapshot.combat.lastExchange.winnerParticipantId) }} · {{ gameSnapshot.combat.lastExchange.dispositionPending ? 'PENDING' : 'COMPLETE' }}</p>
          <p v-if="gameSnapshot.combat.active && gameSnapshot.combat.pending">WAITING {{ gameSnapshot.combat.pending.role }} · {{ gameSnapshot.combat.pending.status }}</p>
          <p v-if="gameSnapshot.combat.lastDamage" data-testid="last-damage">LAST DAMAGE {{ combatParticipantLabel(gameSnapshot, gameSnapshot.combat.lastDamage.ownerParticipantId) }} → {{ combatParticipantLabel(gameSnapshot, gameSnapshot.combat.lastDamage.targetParticipantId) }} · {{ gameSnapshot.combat.lastDamage.outcome }} · NET {{ gameSnapshot.combat.lastDamage.netDamage }} · {{ gameSnapshot.combat.lastDamage.targetDefeated ? 'DEFEATED' : 'ACTIVE' }}</p>
          <select v-if="gameSnapshot.combat.active && gameSnapshot.combat.viewerActions?.canMeleeAttack" v-model="selectedTargetParticipantId" data-testid="combat-target" :disabled="gameBusy">
            <option disabled value="">Choose target</option>
            <option v-for="participantId in gameSnapshot.combat.viewerActions.eligibleTargetParticipantIds" :key="participantId" :value="participantId">{{ combatParticipantLabel(gameSnapshot, participantId) }}</option>
          </select>
          <button v-if="gameSnapshot.combat.active && gameSnapshot.combat.viewerActions?.canMeleeAttack" class="secondary-button" data-testid="combat-attack" :disabled="gameBusy || !gameSnapshot.combat.viewerActions.eligibleTargetParticipantIds.includes(selectedTargetParticipantId)" type="button" @click="meleeAttack({ room, api, token }, gameSnapshot)">Attack</button>
          <button v-if="gameSnapshot.combat.active && gameSnapshot.combat.viewerActions?.canPass" class="secondary-button" data-testid="combat-pass" :disabled="gameBusy" type="button" @click="passCombatTurn({ room, api, token }, gameSnapshot)">Pass</button>
          <template v-if="gameSnapshot.combat.active">
            <button v-for="response in gameSnapshot.combat.viewerActions?.pendingResponse?.availableResponses ?? []" :key="response" class="secondary-button" :data-testid="`combat-response-${response}`" :disabled="gameBusy" type="button" @click="respondToCombat({ room, api, token }, gameSnapshot, response)">{{ response === 'dodge' ? 'Dodge' : 'Fight Back' }}</button>
          </template>
        </section>
      </template>
      <template v-else>
        <p class="muted-copy">The host can initialize the minimal shared roster when the table is ready.</p>
        <button v-if="room.hostPlayerId === currentPlayerId" class="primary-button" :disabled="busy || gameBusy" type="button" @click="initializeGame({ room, api, token })">Initialize check game <span>→</span></button>
        <p v-else class="muted-copy">Waiting for the host to initialize the check game.</p>
      </template>
      <p v-if="gameError" class="error-banner" role="alert">{{ gameError }}</p>
    </section>

    <section
      v-if="gameSnapshot && gameSnapshot.roomId === room.roomId"
      class="narrative-workspace"
      data-testid="narrative-workspace"
    >
      <AiNarrativePanel
        :snapshot="narrativeView?.history ?? null"
        :busy="isNarrativePanelBusy"
        :status="narrativePanelStatus"
      />

      <section class="card narrative-controls-card" data-testid="narrative-batch-panel">
        <div class="section-heading">
          <div>
            <p class="card-kicker">PUBLIC ACTION BATCH</p>
            <h2>Public narration actions</h2>
          </div>
          <span
            v-if="narrativeView"
            class="revision-stamp"
            data-testid="narrative-batch-state"
          >
            {{ narrativeBatchStateLabel(narrativeView.batch.state) }}
          </span>
        </div>

        <template v-if="narrativeView">
          <div class="narrative-batch-meta">
            <span data-testid="narrative-batch-count">
              {{ narrativeView.batch.declarationCount }} submitted
            </span>
            <span
              v-if="narrativeView.batch.hasSubmitted"
              class="narrative-submitted-badge"
              data-testid="narrative-batch-submitted"
            >
              Your action is recorded for this batch.
            </span>
          </div>

          <form
            v-if="ownCharacter"
            class="narrative-form"
            data-testid="narrative-declare-form"
            @submit.prevent="submitNarrativeAction"
          >
            <label for="narrative-action-input">
              Public action for {{ ownCharacter.name }}
              <span class="label-note">public narration input</span>
            </label>
            <p class="muted-copy narrative-public-note">
              Sent to the AI Keeper as public narration input. The room sees the submitted count and generated narration, not a list of raw actions. Do not enter private clues you intend to keep hidden.
            </p>
            <textarea
              id="narrative-action-input"
              v-model="narrativeActionText"
              class="narrative-textarea"
              data-testid="narrative-action-input"
              rows="3"
              :disabled="narrativeBusy || !narrativeView.batch.canSubmit"
              placeholder="Describe your investigator's public action..."
            />
            <p
              class="narrative-byte-counter"
              :class="{ over: isNarrativeActionOverLimit }"
              data-testid="narrative-action-bytes"
            >
              {{ narrativeActionByteCount }} / {{ MAX_NARRATIVE_ACTION_BYTES }} UTF-8 bytes
            </p>
            <p
              v-if="isNarrativeActionOverLimit"
              class="error-banner"
              role="alert"
              data-testid="narrative-action-limit-error"
            >
              Public action must be 1024 UTF-8 bytes or fewer.
            </p>
            <button
              class="secondary-button narrative-submit-button"
              data-testid="narrative-declare-submit"
              type="submit"
              :disabled="!canSubmitNarrativeAction"
            >
              Submit public action <span>→</span>
            </button>
          </form>

          <p
            v-else
            class="muted-copy narrative-no-character"
            data-testid="narrative-no-character"
          >
            Only players controlling an investigator character can submit public actions.
          </p>

          <p
            v-if="isHost && !narrativeView.batch.canGenerate && narrativeView.batch.state !== 'generating'"
            class="muted-copy"
            data-testid="narrative-generate-hint"
          >
            <template v-if="gameSnapshot.combat?.active">Narration is unavailable during active combat.</template>
            <template v-else-if="!room.aiConfiguration?.credentialPresent">Set an API key in the Host AI configuration above to enable narration.</template>
            <template v-else-if="narrativeView.batch.declarationCount === 0">Wait for at least one public action before generating narration.</template>
            <template v-else>Narration is currently unavailable. Check the room state and AI configuration.</template>
          </p>
          <button
            v-if="isHost"
            class="primary-button narrative-generate-button"
            data-testid="narrative-generate-button"
            type="button"
            :disabled="!canHostGenerateNarrative"
            @click="triggerHostGenerateNarrative"
          >
            Generate Keeper narration <span>↗</span>
          </button>
        </template>

        <p
          v-if="narrativeError"
          class="error-banner"
          role="alert"
          data-testid="narrative-error"
        >
          {{ narrativeError }}
        </p>
      </section>
    </section>
  </main>
</template>

<style scoped>
.narrative-controls-card {
  margin-top: 20px;
  padding: clamp(22px, 4vw, 34px);
}

.narrative-batch-meta {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  margin-top: 16px;
  color: var(--muted, #647174);
  font: 600 12px/1.3 "SFMono-Regular", Consolas, monospace;
}

.narrative-submitted-badge {
  color: var(--green, #2d855e);
}

.narrative-public-note {
  margin: 0 0 10px;
  font-size: 13px;
}

.narrative-textarea {
  width: 100%;
  border: 1px solid var(--line, #d6d5c9);
  border-radius: 8px;
  padding: 12px 14px;
  color: var(--ink, #202b2d);
  background: #fffefa;
  font: inherit;
  resize: vertical;
}

.narrative-textarea:focus-visible {
  outline: 3px solid #f0a267;
  outline-offset: 3px;
}

.narrative-byte-counter {
  margin: 8px 0 0;
  color: var(--muted, #647174);
  font: 600 11px/1.2 "SFMono-Regular", Consolas, monospace;
  text-align: right;
}

.narrative-byte-counter.over {
  color: var(--red, #a33f3f);
}

.narrative-no-character {
  margin: 16px 0 0;
  font-size: 14px;
}

.narrative-submit-button {
  margin-top: 16px;
}

.narrative-generate-button {
  margin-top: 18px;
}
</style>

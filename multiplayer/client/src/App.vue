<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue';
import HomeView from './components/HomeView.vue';
import LobbyView from './components/LobbyView.vue';
import RecoveryProofCard from './components/RecoveryProofCard.vue';
import type { CheckResolvedEvent, GameSnapshot, ResumeCampaignRequest, RoomJoinedResponse, RoomSnapshot } from './contracts/rooms';
import { ApiRequestError, isTerminalSessionError, safeApiMessage } from './api/client';
import { RoomsApi } from './api/rooms';
import { formatResumeError } from './recovery/recovery';
import {
  clearPlayerSession,
  restorePlayerSession,
  savePlayerSession,
  type PlayerSession,
} from './state/sessionStorage';
import { createRoomConnection, type RoomConnection, type RoomConnectionStatus } from './realtime/roomConnection';
import { shouldAcceptGameSnapshot } from './state/gameSnapshot';
import './styles.css';

const roomsApi = new RoomsApi();
const room = ref<RoomSnapshot | null>(null);
const gameSnapshot = ref<GameSnapshot | null>(null);
const session = ref<PlayerSession | null>(null);
const busy = ref(false);
const errorMessage = ref('');
const recoveryMessage = ref('');
const recoveryProof = ref('');
const sessionResumed = ref(false);
const connectionStatus = ref<RoomConnectionStatus>('disconnected');
const narrativeRefreshKey = ref(0);
let roomConnection: RoomConnection | null = null;

class ResumeMessage extends Error {}

async function runRequest(action: () => Promise<void>): Promise<void> {
  if (busy.value) {
    return;
  }

  busy.value = true;
  errorMessage.value = '';
  recoveryMessage.value = '';
  try {
    await action();
  } catch (error) {
    errorMessage.value = error instanceof ResumeMessage ? error.message : safeApiMessage(error);
  } finally {
    busy.value = false;
  }
}

async function createRoom(request: { nickname: string; maxPlayers: number }): Promise<void> {
  await runRequest(async () => {
    gameSnapshot.value = null;
    narrativeRefreshKey.value = 0;
    const response = await roomsApi.create(request);
    await enterRoom(response, false);
  });
}

async function joinRoom(request: { inviteCode: string; nickname: string }): Promise<void> {
  await runRequest(async () => {
    gameSnapshot.value = null;
    narrativeRefreshKey.value = 0;
    const response = await roomsApi.join(request);
    await enterRoom(response, false);
  });
}

async function resumeCampaign(request: ResumeCampaignRequest): Promise<void> {
  await runRequest(async () => {
    let response: RoomJoinedResponse;
    try {
      response = await roomsApi.resume(request);
    } catch (error) {
      throw new ResumeMessage(formatResumeError(error));
    }

    gameSnapshot.value = null;
    narrativeRefreshKey.value = 0;
    await enterRoom(response, true);
  });
}

async function enterRoom(response: RoomJoinedResponse, resumed = false): Promise<void> {
  const nextSession: PlayerSession = {
    roomId: response.room.roomId,
    playerId: response.playerId,
    playerSessionToken: response.playerSessionToken,
  };
  recoveryProof.value = response.recoveryProof ?? '';
  sessionResumed.value = resumed;

  const storageSaved = savePlayerSession(nextSession);
  if (!storageSaved) {
    recoveryMessage.value = resumed
      ? '战役已恢复，当前标签页可继续使用，但浏览器会话存储不可用（刷新后需重新恢复）。'
      : '当前标签页可以继续使用，但浏览器存储不可用。';
  } else if (resumed) {
    recoveryMessage.value = response.room.hostPlayerId === response.playerId
      ? '战役已以房主身份恢复并建立新会话，原成员现在可使用各自的个人恢复凭证加入。'
      : '已重新加入恢复后的战役并建立新会话。';
  } else {
    recoveryMessage.value = '';
  }

  session.value = nextSession;
  room.value = response.room;

  if (resumed) {
    try {
      await restoreGameSnapshot(nextSession);
    } catch (error) {
      errorMessage.value = `房间已恢复，但读取游戏状态失败（${safeApiMessage(error)}），正在通过实时连接同步。`;
    }
  }

  await startRealtime(nextSession);
}

async function restoreRoom(): Promise<void> {
  if (busy.value) {
    return;
  }

  const stored = restorePlayerSession();
  if (!stored) {
    return;
  }

  session.value = stored;
  gameSnapshot.value = null;
  narrativeRefreshKey.value = 0;
  recoveryProof.value = '';
  sessionResumed.value = false;
  busy.value = true;
  errorMessage.value = '';
  recoveryMessage.value = '';
  try {
    room.value = await roomsApi.getSnapshot(stored.roomId, stored.playerSessionToken);
    await restoreGameSnapshot(stored);
    recoveryMessage.value = '已恢复当前标签页的会话。';
    await startRealtime(stored);
  } catch (error) {
    if (isTerminalSessionError(error)) {
      clearPlayerSession();
      session.value = null;
      room.value = null;
      errorMessage.value = '保存的会话已失效（房间可能已关闭或服务已重启）。若房主此前已保存战役存档，请在下方使用战役编号与个人恢复凭证恢复战役。';
    } else {
      errorMessage.value = `${safeApiMessage(error)}。已保留当前标签页会话，请在服务恢复后刷新重试。`;
    }
  } finally {
    busy.value = false;
  }
}

async function restoreGameSnapshot(stored: PlayerSession): Promise<void> {
  try {
    acceptGameSnapshot(await roomsApi.getGame(stored.roomId, stored.playerSessionToken));
  } catch (error) {
    if (!(error instanceof ApiRequestError && error.status === 404)) {
      throw error;
    }
  }
}

function acceptGameSnapshot(snapshot: GameSnapshot): void {
  if (session.value && shouldAcceptGameSnapshot(gameSnapshot.value, snapshot, session.value.roomId)) {
    gameSnapshot.value = snapshot;
  }
}

async function startRealtime(nextSession: PlayerSession): Promise<void> {
  if (roomConnection) {
    await roomConnection.stop();
  }

  roomConnection = createRoomConnection({
    onSnapshot: (snapshot) => { room.value = snapshot; },
    onGameSnapshot: acceptGameSnapshot,
    onCheckResolved: (event: CheckResolvedEvent) => {
      recoveryMessage.value = `检定已完成，游戏版本 ${event.gameRevision}。`;
    },
    onNarrativeChanged: (event) => {
      if (session.value?.roomId === nextSession.roomId
        && session.value.playerSessionToken === nextSession.playerSessionToken
        && event.roomId === nextSession.roomId) {
        narrativeRefreshKey.value += 1;
      }
    },
    onRoomClosed: () => { void handleRoomClosed(); },
    onStatus: (status) => { connectionStatus.value = status; },
  });

  try {
    await roomConnection.start(nextSession.playerSessionToken);
  } catch {
    errorMessage.value = errorMessage.value
      ? `${errorMessage.value} 实时连接失败，可刷新大厅重试。`
      : '实时连接失败，可刷新大厅重试。';
  }
}

async function handleRoomClosed(): Promise<void> {
  await roomConnection?.stop();
  roomConnection = null;
  clearPlayerSession();
  session.value = null;
  room.value = null;
  gameSnapshot.value = null;
  narrativeRefreshKey.value = 0;
  recoveryProof.value = '';
  sessionResumed.value = false;
  recoveryMessage.value = '房间已由房主关闭。';
  errorMessage.value = '';
}

async function toggleReady(): Promise<void> {
  if (!session.value || !room.value) return;
  const current = room.value.players.find((player) => player.playerId === session.value?.playerId);
  await runRequest(async () => {
    room.value = await roomsApi.ready(room.value!.roomId, session.value!.playerSessionToken, { isReady: !current?.isReady });
  });
}

async function leaveRoom(): Promise<void> {
  if (!session.value || !room.value) return;
  await runRequest(async () => {
    await roomsApi.leave(room.value!.roomId, session.value!.playerSessionToken);
    await roomConnection?.stop();
    roomConnection = null;
    clearPlayerSession();
    session.value = null;
    room.value = null;
    gameSnapshot.value = null;
    narrativeRefreshKey.value = 0;
    recoveryProof.value = '';
    sessionResumed.value = false;
    recoveryMessage.value = '';
  });
}

function clearRecoveryProof(): void {
  recoveryProof.value = '';
}

onMounted(() => { void restoreRoom(); });
onBeforeUnmount(() => {
  recoveryProof.value = '';
  sessionResumed.value = false;
  void roomConnection?.stop();
});
</script>

<template>
  <div class="app-frame">
    <div class="topline"><span>TRPG AI 主持人助手</span><span>多人跑团 / AI 守秘人</span></div>
    <HomeView
      v-if="!room"
      :busy="busy"
      :error-message="errorMessage"
      :status-message="recoveryMessage"
      @create="createRoom"
      @join="joinRoom"
      @resume="resumeCampaign"
    />
    <div v-if="room && recoveryMessage" class="lobby-banner-wrap">
      <p class="status-banner app-status-banner" role="status" data-testid="session-status-banner">{{ recoveryMessage }}</p>
    </div>
    <div v-if="room && recoveryProof" class="lobby-banner-wrap">
      <RecoveryProofCard
        :recovery-proof="recoveryProof"
        :is-host="room.hostPlayerId === session!.playerId"
        :resumed="sessionResumed"
        @clear="clearRecoveryProof"
      />
    </div>
    <LobbyView
      v-if="room"
      :room="room"
      :game-snapshot="gameSnapshot"
      :current-player-id="session!.playerId"
      :busy="busy"
      :error-message="errorMessage"
      :connection-status="connectionStatus"
      :narrative-refresh-key="narrativeRefreshKey"
      :api="roomsApi"
      :token="session!.playerSessionToken"
      @ready="toggleReady"
      @leave="leaveRoom"
      @snapshot="room = $event"
      @game-snapshot="acceptGameSnapshot"
    />
  </div>
</template>

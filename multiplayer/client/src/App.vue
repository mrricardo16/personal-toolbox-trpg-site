<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue';
import HomeView from './components/HomeView.vue';
import LobbyView from './components/LobbyView.vue';
import type { CheckResolvedEvent, GameSnapshot, ResumeCampaignRequest, RoomJoinedResponse, RoomSnapshot } from './contracts/rooms';
import { ApiRequestError, isTerminalSessionError, safeApiMessage } from './api/client';
import { RoomsApi } from './api/rooms';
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
const showRecoveryProof = ref(false);
const connectionStatus = ref<RoomConnectionStatus>('disconnected');
const narrativeRefreshKey = ref(0);
let roomConnection: RoomConnection | null = null;

async function runRequest(action: () => Promise<void>): Promise<void> {
  busy.value = true;
  errorMessage.value = '';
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
    await enterRoom(response);
  });
}

async function joinRoom(request: { inviteCode: string; nickname: string }): Promise<void> {
  await runRequest(async () => {
    gameSnapshot.value = null;
    narrativeRefreshKey.value = 0;
    const response = await roomsApi.join(request);
    await enterRoom(response);
  });
}

async function resumeCampaign(request: ResumeCampaignRequest): Promise<void> {
  await runRequest(async () => {
    try {
      const response = await roomsApi.resume(request);
      gameSnapshot.value = null;
      narrativeRefreshKey.value = 0;
      await enterRoom(response, true);
    } catch (error) {
      if (error instanceof ApiRequestError) {
        switch (error.serverCode) {
          case 'checkpoint_recovery_proof_rejected': throw new ResumeMessage('恢复凭证无效或已使用，请核对战役编号和凭证。');
          case 'checkpoint_host_must_resume': throw new ResumeMessage('请等房主恢复战役后再试。');
          case 'checkpoint_room_already_active': throw new ResumeMessage('房间或该成员会话已在运行。');
          case 'checkpoint_stale_revision': throw new ResumeMessage('存档版本已变化，请重新提交恢复。');
          case 'checkpoint_data_corrupted': throw new ResumeMessage('存档完整性校验失败，无法恢复。');
          case 'checkpoint_unsupported_combat_state':
          case 'checkpoint_unsupported_runtime_state': throw new ResumeMessage('当前存档包含暂不支持恢复的状态。');
        }
      }
      throw error;
    }
  });
}

class ResumeMessage extends Error {}

async function enterRoom(response: RoomJoinedResponse, resumed = false): Promise<void> {
  const nextSession = {
    roomId: response.room.roomId,
    playerId: response.playerId,
    playerSessionToken: response.playerSessionToken,
  };
  recoveryProof.value = response.recoveryProof ?? '';
  showRecoveryProof.value = false;
  if (!savePlayerSession(nextSession)) {
    recoveryMessage.value = '当前标签页可以继续使用，但浏览器存储不可用。';
  }
  session.value = nextSession;
  room.value = response.room;
  if (resumed) {
    await restoreGameSnapshot(nextSession);
  }
  await startRealtime(nextSession);
}

async function restoreRoom(): Promise<void> {
  const stored = restorePlayerSession();
  if (!stored) {
    return;
  }

  session.value = stored;
  gameSnapshot.value = null;
  narrativeRefreshKey.value = 0;
  busy.value = true;
  errorMessage.value = '';
  try {
    room.value = await roomsApi.getSnapshot(stored.roomId, stored.playerSessionToken);
    await restoreGameSnapshot(stored);
    recoveryMessage.value = '已恢复当前标签页的会话。';
    await startRealtime(stored);
  } catch (error) {
    errorMessage.value = safeApiMessage(error);
    if (isTerminalSessionError(error)) {
      clearPlayerSession();
      session.value = null;
      recoveryMessage.value = '保存的会话已失效。';
    } else {
      recoveryMessage.value = '已找到会话，请在服务恢复后重试。';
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
    errorMessage.value = '实时连接失败，可刷新大厅重试。';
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
  showRecoveryProof.value = false;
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
    showRecoveryProof.value = false;
  });
}

onMounted(() => { void restoreRoom(); });
onBeforeUnmount(() => { void roomConnection?.stop(); });
</script>

<template>
  <div class="app-frame">
    <div class="topline"><span>TRPG AI 主持人助手</span><span>多人跑团 / AI 守秘人</span></div>
    <HomeView v-if="!room" :busy="busy" :error-message="errorMessage || recoveryMessage" @create="createRoom" @join="joinRoom" @resume="resumeCampaign" />
    <section v-if="room && recoveryProof" class="card game-card">
      <h2>个人恢复凭证</h2>
      <p class="muted-copy">请在离开页面前自行保存。凭证仅供本人使用，每次恢复成功后会更换。</p>
      <button class="quiet-button" type="button" @click="showRecoveryProof = !showRecoveryProof">
        {{ showRecoveryProof ? '隐藏凭证' : '显示凭证' }}
      </button>
      <input v-if="showRecoveryProof" :value="recoveryProof" readonly aria-label="个人恢复凭证" spellcheck="false" />
    </section>
    <LobbyView v-if="room" :room="room" :game-snapshot="gameSnapshot" :current-player-id="session!.playerId" :busy="busy" :error-message="errorMessage" :connection-status="connectionStatus" :narrative-refresh-key="narrativeRefreshKey" :api="roomsApi" :token="session!.playerSessionToken" @ready="toggleReady" @leave="leaveRoom" @snapshot="room = $event" @game-snapshot="acceptGameSnapshot" />
  </div>
</template>

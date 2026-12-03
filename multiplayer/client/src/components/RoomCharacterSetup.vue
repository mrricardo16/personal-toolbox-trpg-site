<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue';
import type { RoomsApi } from '../api/rooms';
import { safeApiMessage } from '../api/client';
import type { GameSnapshot, RoomSnapshot } from '../contracts/rooms';
import type { CharacterCreationServiceAdapter, RoomCharacterSheetsSnapshot, ValidatedCharacterSheetV1 } from '../character/contracts';
import Coc7CharacterEditor from '../character/Coc7CharacterEditor.vue';

const props = defineProps<{ room: RoomSnapshot; token: string; currentPlayerId: string; api: RoomsApi; busy: boolean }>();
const emit = defineEmits<{ initialized: [snapshot: GameSnapshot]; demo: [] }>();
const view = ref<RoomCharacterSheetsSnapshot | null>(null);
const error = ref('');
const loading = ref(false);
const starting = ref(false);
const editorOpen = ref(false);
let generation = 0;
let disposed = false;
const isHost = computed(() => props.room.hostPlayerId === props.currentPlayerId);
const prepared = computed(() => view.value?.preparedPlayerIds ?? []);
const allPrepared = computed(() => props.room.players.length > 0 && props.room.players.every(p => prepared.value.includes(p.playerId)));

async function refresh(): Promise<void> {
  const sequence = ++generation;
  const roomId = props.room.roomId;
  const token = props.token;
  loading.value = true;
  error.value = '';
  try {
    const result = await props.api.getCharacterSheets(roomId, token);
    if (!disposed && sequence === generation && props.room.roomId === roomId && props.token === token && result.roomId === roomId) {
      view.value = result;
    }
  } catch (e) {
    if (!disposed && sequence === generation) error.value = safeApiMessage(e);
  } finally {
    if (!disposed && sequence === generation) loading.value = false;
  }
}

const adapter: CharacterCreationServiceAdapter = {
  rollCoc5: () => props.api.rollCharacterCoc5(props.room.roomId, props.token),
  rollLuck: () => props.api.rollCharacterLuck(props.room.roomId, props.token),
  submitDraft: draft => props.api.submitCharacterSheet(props.room.roomId, props.token, draft),
};

function accepted(sheet: ValidatedCharacterSheetV1): void {
  if (disposed || sheet.roomId !== props.room.roomId || sheet.ownerPlayerId !== props.currentPlayerId) return;
  editorOpen.value = false;
  void refresh();
}

async function start(): Promise<void> {
  if (!isHost.value || !allPrepared.value || starting.value || props.busy) return;
  const roomId = props.room.roomId;
  const token = props.token;
  starting.value = true;
  error.value = '';
  try {
    const result = await props.api.initializeFromSheets(roomId, token);
    if (!disposed && props.room.roomId === roomId && props.token === token && result.roomId === roomId) emit('initialized', result);
  } catch (e) {
    if (!disposed && props.room.roomId === roomId && props.token === token) {
      error.value = safeApiMessage(e);
      // Recover a committed initialization without retrying the mutation.
      try {
        const result = await props.api.getGame(roomId, token);
        if (!disposed && props.room.roomId === roomId && props.token === token && result.roomId === roomId) emit('initialized', result);
      } catch { /* No game to recover. */ }
      if (!disposed) void refresh();
    }
  } finally {
    if (!disposed) starting.value = false;
  }
}

watch(() => [props.room.roomId, props.token, props.currentPlayerId] as const, () => {
  view.value = null;
  editorOpen.value = false;
  void refresh();
}, { immediate: true });
watch(() => props.room.revision, () => { void refresh(); });
onBeforeUnmount(() => { disposed = true; generation++; });
</script>

<template>
  <section class="character-room-setup" data-testid="character-room-setup">
    <h3>调查员角色卡</h3>
    <p>每位玩家先创建自己的角色卡，房主再使用已校验的角色开启跑团。</p>
    <p data-testid="character-prepared-count">已提交 {{ prepared.length }} / {{ room.players.length }}</p>
    <button class="secondary-button" type="button" :disabled="loading || starting" data-testid="refresh-character-sheets" @click="refresh">刷新角色卡状态</button>
    <p v-if="view?.ownSheet" data-testid="own-sheet-summary">我的调查员：{{ view.ownSheet.profile.name }} · {{ view.ownSheet.occupationName }} · 初始 HP {{ view.ownSheet.derived.initialHp }} · 初始 SAN {{ view.ownSheet.derived.initialSan }}</p>
    <button class="secondary-button" type="button" :disabled="starting || busy" data-testid="open-character-editor" @click="editorOpen = !editorOpen">{{ editorOpen ? '收起编辑器' : view?.ownSheet ? '重新创建角色卡' : '创建角色卡' }}</button>
    <Coc7CharacterEditor v-if="editorOpen" :key="room.roomId + ':' + currentPlayerId" :adapter="adapter" @validated="accepted" />
    <button v-if="isHost" class="primary-button" type="button" data-testid="initialize-from-sheets" :disabled="!allPrepared || loading || starting || busy" @click="start">使用角色卡开启跑团</button>
    <button v-if="isHost && view && prepared.length === 0" class="secondary-button" type="button" :disabled="starting || loading || busy" @click="emit('demo')">初始化游戏（示例角色）</button>
    <p v-if="error" role="alert" class="error-banner">{{ error }}</p>
  </section>
</template>

<style scoped>
.character-room-setup { display: grid; gap: .7rem; min-width: 0; }
.character-room-setup > button { justify-self: start; }
</style>

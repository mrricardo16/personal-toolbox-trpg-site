<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue';
import type { RoomsApi } from '../api/rooms';
import type { CheckpointStatus, CheckpointSummary } from '../contracts/checkpoint';
import { formatCheckpointRefreshError, formatCheckpointSaveError } from '../recovery/recovery';

const props = defineProps<{
  roomId: string;
  token: string;
  api: Pick<RoomsApi, 'getCheckpoint' | 'saveCheckpoint'>;
}>();

const status = ref<CheckpointStatus | null>(null);
const busy = ref(false);
const message = ref('');
const error = ref('');
let scope = 0;

function isSummary(value: CheckpointSummary): boolean {
  return Boolean(value) && Number.isSafeInteger(value.checkpointRevision) && value.checkpointRevision > 0
    && Number.isSafeInteger(value.gameRevision) && value.gameRevision > 0;
}

async function refresh(): Promise<void> {
  if (busy.value) return;
  const currentScope = scope;
  busy.value = true;
  error.value = '';
  message.value = '';
  try {
    const loaded = await props.api.getCheckpoint(props.roomId, props.token);
    if (typeof loaded?.enabled !== 'boolean' || (loaded.checkpoint !== null && !isSummary(loaded.checkpoint))) {
      throw new Error('Invalid checkpoint metadata');
    }
    if (currentScope === scope) status.value = loaded;
  } catch (failure) {
    if (currentScope !== scope) return;
    status.value = null;
    error.value = formatCheckpointRefreshError(failure);
  } finally {
    if (currentScope === scope) busy.value = false;
  }
}

async function save(): Promise<void> {
  if (busy.value || !status.value?.enabled) return;
  const currentScope = scope;
  const expectedRevision = status.value.checkpoint?.checkpointRevision ?? 0;
  busy.value = true;
  error.value = '';
  message.value = '';
  try {
    const receipt = await props.api.saveCheckpoint(props.roomId, props.token, expectedRevision);
    if (!isSummary(receipt) || receipt.checkpointRevision !== expectedRevision + 1) {
      throw new Error('Invalid checkpoint receipt');
    }
    if (currentScope !== scope) return;
    status.value = { enabled: true, checkpoint: receipt };
    message.value = '已保存当前战役。';
  } catch (failure) {
    if (currentScope !== scope) return;
    const mapped = formatCheckpointSaveError(failure);
    if (mapped.invalidateStatus) {
      status.value = null;
    }
    error.value = mapped.message;
  } finally {
    if (currentScope === scope) busy.value = false;
  }
}

async function copyCampaignId(): Promise<void> {
  const id = status.value?.checkpoint?.campaignId;
  if (!id) return;
  error.value = '';
  message.value = '';
  try {
    if (!navigator.clipboard || typeof navigator.clipboard.writeText !== 'function') {
      throw new Error('Clipboard unavailable');
    }
    await navigator.clipboard.writeText(id);
    message.value = '已复制战役编号，可分享给本局原成员（请勿分享个人恢复凭证）。';
  } catch {
    error.value = '当前浏览器不支持自动复制，请手动复制上方战役编号。';
  }
}

watch(() => [props.roomId, props.token, props.api], () => {
  scope++;
  status.value = null;
  busy.value = false;
  void refresh();
}, { immediate: true });
onBeforeUnmount(() => { scope++; });
</script>

<template>
  <section class="card game-card" data-testid="host-checkpoint-panel" :aria-busy="busy ? 'true' : undefined">
    <h2>战役存档</h2>
    <p class="muted-copy">首次保存后，请将战役编号分享给原成员；各成员须各自私密保管个人恢复凭证。服务重启后，由房主先恢复战役。</p>
    <p v-if="status?.enabled === false" class="muted-copy">服务器尚未启用战役存档。</p>
    <p v-else-if="status?.checkpoint" class="muted-copy">
      最近存档：第 {{ status.checkpoint.checkpointRevision }} 版（游戏第 {{ status.checkpoint.gameRevision }} 版）
    </p>
    <div v-if="status?.checkpoint?.campaignId" class="campaign-id-row">
      <p class="muted-copy">
        战役编号 <code data-testid="checkpoint-campaign-id">{{ status.checkpoint.campaignId }}</code>
      </p>
      <button
        class="inline-toggle-button"
        type="button"
        data-testid="checkpoint-copy-campaign-id"
        :disabled="busy"
        @click="copyCampaignId"
      >
        复制战役编号
      </button>
    </div>
    <p v-if="status?.enabled && !status.checkpoint" class="muted-copy">此战役尚未存档。</p>
    <button
      v-if="status?.enabled"
      class="secondary-button"
      type="button"
      data-testid="checkpoint-save"
      :disabled="busy"
      @click="save"
    >
      {{ busy ? '保存中…' : '保存当前战役' }}
    </button>
    <button
      class="quiet-button"
      type="button"
      data-testid="checkpoint-refresh"
      :disabled="busy"
      @click="refresh"
    >
      {{ busy ? '读取中…' : '刷新存档状态' }}
    </button>
    <p role="status" :class="{ 'success-banner': message }">{{ message }}</p>
    <p role="alert" :class="{ 'error-banner': error }">{{ error }}</p>
  </section>
</template>

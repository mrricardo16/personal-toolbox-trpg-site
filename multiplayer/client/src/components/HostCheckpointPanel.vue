<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue';
import { ApiRequestError } from '../api/client';
import type { RoomsApi } from '../api/rooms';
import type { CheckpointStatus, CheckpointSummary } from '../contracts/checkpoint';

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
  } catch {
    if (currentScope !== scope) return;
    status.value = null;
    error.value = '无法读取存档状态，请刷新后重试。';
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
    switch (failure instanceof ApiRequestError ? failure.serverCode : undefined) {
      case 'checkpoint_stale_revision':
      case 'checkpoint_already_exists':
        status.value = null;
        error.value = '存档版本已变化，请刷新存档状态后再保存。';
        break;
      case 'checkpoint_unsupported_combat_state':
        error.value = '当前战斗状态暂不支持存档。';
        break;
      case 'checkpoint_unsupported_runtime_state':
        error.value = '当前游戏状态暂不支持存档。请先处理待完成的行动或叙事。';
        break;
      case 'checkpoint_payload_too_large':
        error.value = '当前战役数据超过存档上限。';
        break;
      default:
        status.value = null;
        error.value = '未能确认存档结果，请刷新存档状态。';
    }
  } finally {
    if (currentScope === scope) busy.value = false;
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
  <section class="card game-card" data-testid="host-checkpoint-panel">
    <h2>战役存档</h2>
    <p class="muted-copy">首次保存后，请将战役编号分享给原成员。服务重启后，由房主先恢复战役。</p>
    <p v-if="status?.enabled === false" class="muted-copy">服务器尚未启用战役存档。</p>
    <p v-else-if="status?.checkpoint" class="muted-copy">
      最近存档：第 {{ status.checkpoint.checkpointRevision }} 版（游戏第 {{ status.checkpoint.gameRevision }} 版）
    </p>
    <p v-if="status?.checkpoint?.campaignId" class="muted-copy">
      战役编号 <code>{{ status.checkpoint.campaignId }}</code>
    </p>
    <p v-if="status?.enabled && !status.checkpoint" class="muted-copy">此战役尚未存档。</p>
    <button v-if="status?.enabled" class="secondary-button" type="button" data-testid="checkpoint-save"
      :disabled="busy" @click="save">保存当前战役</button>
    <button class="quiet-button" type="button" data-testid="checkpoint-refresh"
      :disabled="busy" @click="refresh">刷新存档状态</button>
    <p role="status" :class="{ 'success-banner': message }">{{ message }}</p>
    <p role="alert" :class="{ 'error-banner': error }">{{ error }}</p>
  </section>
</template>

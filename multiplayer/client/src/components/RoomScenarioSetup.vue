<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import type { RoomsApi } from '../api/rooms';
import ScenarioSelectorPanel from '../scenario/ScenarioSelectorPanel.vue';
import { formatScenarioErrorMessage, type RoomScenarioCatalogSnapshot } from '../scenario/contracts';

const props = defineProps<{
  roomId: string;
  token: string;
  api: RoomsApi;
  isHost: boolean;
  busy: boolean;
}>();

const catalog = ref<RoomScenarioCatalogSnapshot | null>(null);
const loading = ref(false);
const errorMessage = ref('');
const refreshKey = ref(0);
const adapter = computed(() => props.api.scenarioAdapter(props.roomId, props.token));

function refresh(): void {
  refreshKey.value++;
}

watch(
  () => [props.roomId, props.token, props.api, refreshKey.value] as const,
  async ([roomId, token, api], previous, onCleanup) => {
    let active = true;
    onCleanup(() => { active = false; });
    if (!previous || previous[0] !== roomId || previous[1] !== token || previous[2] !== api) {
      catalog.value = null;
    }

    loading.value = true;
    errorMessage.value = '';
    try {
      const snapshot = await api.getScenarioCatalog(roomId, token);
      if (active) catalog.value = snapshot;
    } catch (error) {
      if (active) errorMessage.value = formatScenarioErrorMessage(error);
    } finally {
      if (active) loading.value = false;
    }
  },
  { immediate: true },
);
</script>

<template>
  <div data-testid="room-scenario-setup">
    <ScenarioSelectorPanel
      v-if="catalog"
      :is-host="isHost"
      :catalog="catalog.catalog"
      :selected-ref="catalog.pinned?.ref ?? null"
      :busy="busy || loading"
      :client="adapter"
      @select="refresh"
      @imported="refresh"
    />
    <p v-if="errorMessage" role="alert">{{ errorMessage }}</p>
    <button
      class="secondary-button"
      type="button"
      :disabled="busy || loading"
      data-testid="scenario-refresh"
      @click="refresh"
    >{{ loading ? '正在读取剧本…' : '刷新剧本目录' }}</button>
  </div>
</template>

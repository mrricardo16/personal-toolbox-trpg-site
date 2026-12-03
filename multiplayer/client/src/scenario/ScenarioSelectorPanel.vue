<script setup lang="ts">
import { computed, ref } from 'vue';
import {
  MAX_SCENARIO_IMPORT_BYTES,
  formatDifficultyLabel,
  formatEndingOutcomeLabel,
  formatScenarioErrorMessage,
  formatSkillLabel,
  measureUtf8Bytes,
  shortHash,
  validateImportDraft,
  type ScenarioAdapterClient,
  type ScenarioAuthorImportPreview,
  type ScenarioPublicSummary,
  type ScenarioRef,
} from './contracts';

const props = withDefaults(
  defineProps<{
    isHost: boolean;
    catalog: ScenarioPublicSummary[];
    selectedRef?: ScenarioRef | null;
    busy?: boolean;
    client?: ScenarioAdapterClient;
  }>(),
  {
    selectedRef: null,
    busy: false,
    client: undefined,
  },
);

const emit = defineEmits<{
  select: [ref: ScenarioRef];
  imported: [preview: ScenarioAuthorImportPreview];
}>();

const activeCatalogKey = ref<string | null>(null);
const rawJsonDraft = ref('');
const authorPreview = ref<ScenarioAuthorImportPreview | null>(null);
const localBusy = ref(false);
const errorMessage = ref('');
const statusMessage = ref('');

const isBusy = computed(() => props.busy || localBusy.value);

const draftByteCount = computed(() => measureUtf8Bytes(rawJsonDraft.value));

const activeBriefingScenario = computed<ScenarioPublicSummary | null>(() => {
  if (props.catalog.length === 0) return null;
  if (activeCatalogKey.value) {
    const matched = props.catalog.find((item) => refKey(item.ref) === activeCatalogKey.value);
    if (matched) return matched;
  }
  if (props.selectedRef) {
    const pinned = props.catalog.find((item) => refKey(item.ref) === refKey(props.selectedRef!));
    if (pinned) return pinned;
  }
  return props.catalog[0] ?? null;
});

function refKey(refValue: ScenarioRef): string {
  return `${refValue.scenarioId}@v${refValue.version}#${refValue.contentSha256}`;
}

function isPinned(refValue: ScenarioRef): boolean {
  return props.selectedRef !== null && refKey(props.selectedRef) === refKey(refValue);
}

function inspectCatalogScenario(summary: ScenarioPublicSummary): void {
  activeCatalogKey.value = refKey(summary.ref);
  errorMessage.value = '';
}

async function handleSelectScenario(summary: ScenarioPublicSummary): Promise<void> {
  if (!props.isHost || isBusy.value || props.selectedRef) return;
  errorMessage.value = '';
  statusMessage.value = '';

  if (!props.client) {
    emit('select', summary.ref);
    statusMessage.value = `已请求选定剧本《${summary.title}》v${summary.ref.version}。`;
    return;
  }

  localBusy.value = true;
  try {
    const confirmed = await props.client.selectScenario(summary.ref);
    emit('select', confirmed.ref);
    statusMessage.value = `房间已锁定剧本《${confirmed.title}》v${confirmed.ref.version}。`;
  } catch (error) {
    errorMessage.value = formatScenarioErrorMessage(error);
  } finally {
    localBusy.value = false;
  }
}

async function handlePreviewImport(): Promise<void> {
  if (!props.isHost || isBusy.value) return;
  errorMessage.value = '';
  statusMessage.value = '';
  authorPreview.value = null;

  const check = validateImportDraft(rawJsonDraft.value);
  if (!check.valid) {
    errorMessage.value = check.errorMessage ?? '剧本 JSON 无效。';
    return;
  }

  if (!props.client) {
    errorMessage.value = '尚未接入服务端剧本适配器，无法执行服务端校验预览。';
    return;
  }

  localBusy.value = true;
  try {
    const preview = await props.client.previewImport(rawJsonDraft.value);
    authorPreview.value = preview;
    statusMessage.value = preview.wasAlreadyPresent
      ? `服务端校验通过：版本 v${preview.ref.version} 已存在于目录中（内容一致）。`
      : `服务端校验通过：已生成《${preview.title}》v${preview.ref.version} 的导入预览。`;
  } catch (error) {
    errorMessage.value = formatScenarioErrorMessage(error);
  } finally {
    localBusy.value = false;
  }
}

async function handleConfirmImport(): Promise<void> {
  if (!props.isHost || isBusy.value) return;
  errorMessage.value = '';
  statusMessage.value = '';

  const check = validateImportDraft(rawJsonDraft.value);
  if (!check.valid) {
    errorMessage.value = check.errorMessage ?? '剧本 JSON 无效。';
    return;
  }

  if (!props.client) {
    errorMessage.value = '尚未接入服务端剧本适配器，无法执行导入。';
    return;
  }

  localBusy.value = true;
  try {
    const imported = await props.client.importScenario(rawJsonDraft.value);
    authorPreview.value = imported;
    emit('imported', imported);
    statusMessage.value = imported.wasAlreadyPresent
      ? `剧本《${imported.title}》v${imported.ref.version} 已存在，本次导入幂等完成。`
      : `剧本《${imported.title}》v${imported.ref.version} 已成功导入服务端目录。`;
  } catch (error) {
    errorMessage.value = formatScenarioErrorMessage(error);
  } finally {
    localBusy.value = false;
  }
}
</script>

<template>
  <section class="card scenario-selector-panel" data-testid="scenario-selector-panel">
    <div class="section-heading">
      <div>
        <p class="card-kicker">SCENARIO CATALOG</p>
        <h2>剧本目录与选择</h2>
      </div>
      <span class="revision-stamp">
        {{ isHost ? '房主管理视图' : '玩家公开提要视图' }}
      </span>
    </div>

    <p v-if="errorMessage" class="error-banner" role="alert" data-testid="scenario-error">
      {{ errorMessage }}
    </p>
    <p v-if="statusMessage" class="success-banner" role="status" data-testid="scenario-status">
      {{ statusMessage }}
    </p>

    <div v-if="catalog.length === 0" class="muted-copy" data-testid="scenario-catalog-empty">
      当前服务端目录尚无可用剧本。{{ isHost ? '房主可在下方导入结构化 JSON v1 剧本。' : '请等待房主导入并选定剧本。' }}
    </div>

    <ul v-else class="scenario-catalog-list" data-testid="scenario-catalog-list">
      <li
        v-for="item in catalog"
        :key="refKey(item.ref)"
        :class="{ selected: isPinned(item.ref) }"
        :data-testid="`scenario-item-${item.ref.scenarioId}-v${item.ref.version}`"
      >
        <div class="scenario-item-header">
          <div>
            <strong>{{ item.title }}</strong>
            <span class="scenario-badge">v{{ item.ref.version }}</span>
            <span v-if="item.metadata.difficulty" class="scenario-badge">{{ item.metadata.difficulty }}</span>
            <span v-if="isPinned(item.ref)" class="scenario-badge pinned">已锁定</span>
          </div>
          <span class="scenario-hash">{{ item.ref.scenarioId }} · {{ shortHash(item.ref.contentSha256) }}</span>
        </div>

        <p v-if="item.briefing.subtitle" class="muted-copy">{{ item.briefing.subtitle }}</p>

        <div class="scenario-meta-row">
          <span>场景 {{ item.sceneCount }} 个</span>
          <span>结局 {{ item.endingCount }} 个</span>
          <span v-if="item.metadata.estimatedMinutes">约 {{ item.metadata.estimatedMinutes }} 分钟</span>
          <span v-for="theme in item.metadata.themes" :key="theme" class="scenario-tag">{{ theme }}</span>
        </div>

        <div class="scenario-item-actions">
          <button
            type="button"
            class="secondary-button"
            :disabled="isBusy"
            :data-testid="`scenario-briefing-btn-${item.ref.scenarioId}-v${item.ref.version}`"
            @click="inspectCatalogScenario(item)"
          >
            查看无剧透提要
          </button>
          <button
            v-if="isHost"
            type="button"
            class="primary-button"
            :disabled="isBusy || selectedRef !== null"
            :data-testid="`scenario-select-btn-${item.ref.scenarioId}-v${item.ref.version}`"
            @click="handleSelectScenario(item)"
          >
            {{ isPinned(item.ref) ? '当前已选定' : '选定此剧本' }}
          </button>
        </div>
      </li>
    </ul>

    <div
      v-if="activeBriefingScenario"
      class="scenario-briefing-box"
      data-testid="scenario-public-briefing"
    >
      <h3>无剧透前情提要 · {{ activeBriefingScenario.title }}</h3>
      <p v-if="activeBriefingScenario.briefing.era" class="muted-copy">
        时代与地点：{{ activeBriefingScenario.briefing.era }}
      </p>
      <p><strong>调查员身份：</strong>{{ activeBriefingScenario.briefing.playerRole }}</p>
      <p><strong>事件缘起：</strong>{{ activeBriefingScenario.briefing.premise }}</p>
      <div v-if="activeBriefingScenario.briefing.knownFacts.length > 0">
        <strong>已知情况：</strong>
        <ul>
          <li v-for="(fact, idx) in activeBriefingScenario.briefing.knownFacts" :key="idx">
            {{ fact }}
          </li>
        </ul>
      </div>
      <div>
        <strong>调查目标：</strong>
        <ul>
          <li v-for="(objective, idx) in activeBriefingScenario.briefing.objectives" :key="idx">
            {{ objective }}
          </li>
        </ul>
      </div>
      <p><strong>开场描述：</strong>{{ activeBriefingScenario.briefing.opening }}</p>
      <p v-if="activeBriefingScenario.briefing.contentNote" class="muted-copy">
        {{ activeBriefingScenario.briefing.contentNote }}
      </p>
    </div>

    <p v-if="!isHost" class="muted-copy" data-testid="scenario-member-readonly-note">
      仅房主可导入或选定剧本。隐藏线索与主持笔记仅保存在服务端，不会下发至客户端。
    </p>

    <div v-if="isHost" class="scenario-import-section" data-testid="scenario-host-import">
      <h3>房主导入剧本（JSON v1）</h3>
      <p class="muted-copy">
        所有剧本必须经服务端严格校验、规范化哈希与图连通性检查后生效；主持笔记与隐藏线索文本仅留存服务端。
      </p>
      <label for="scenario-json-input">
        剧本 JSON 文本（UTF-8 上限 {{ Math.floor(MAX_SCENARIO_IMPORT_BYTES / 1024) }} KiB，当前 {{ draftByteCount }} 字节）
      </label>
      <textarea
        id="scenario-json-input"
        v-model="rawJsonDraft"
        rows="8"
        placeholder="在此粘贴符合 schemaVersion=1 的结构化剧本 JSON..."
        :disabled="isBusy"
        data-testid="scenario-json-input"
      />
      <div class="scenario-import-actions">
        <button
          type="button"
          class="secondary-button"
          :disabled="isBusy"
          data-testid="scenario-preview-btn"
          @click="handlePreviewImport"
        >
          服务端校验预览
        </button>
        <button
          type="button"
          class="primary-button"
          :disabled="isBusy"
          data-testid="scenario-import-btn"
          @click="handleConfirmImport"
        >
          确认导入目录
        </button>
      </div>

      <div
        v-if="authorPreview"
        class="scenario-author-preview"
        data-testid="scenario-author-preview"
      >
        <h4>服务端导入预览结果</h4>
        <div class="scenario-meta-row">
          <span>标题：{{ authorPreview.title }}</span>
          <span>标识：{{ authorPreview.ref.scenarioId }} v{{ authorPreview.ref.version }}</span>
          <span>SHA-256：{{ shortHash(authorPreview.ref.contentSha256) }}</span>
          <span>初始场景：{{ authorPreview.initialSceneId }}</span>
        </div>
        <div class="scenario-meta-row">
          <span>场景 {{ authorPreview.sceneCount }}</span>
          <span>结局 {{ authorPreview.endingCount }}</span>
          <span>行动 {{ authorPreview.actionCount }}</span>
          <span>出口 {{ authorPreview.exitCount }}</span>
          <span>公开事件 {{ authorPreview.publicEventCount }}</span>
          <span>私有线索 {{ authorPreview.privateClueCount }}（仅服务端保存）</span>
          <span v-if="authorPreview.hasKeeperGuide">含主持总览（仅服务端保存）</span>
        </div>

        <ul class="scenario-scene-summary-list" data-testid="scenario-author-scenes">
          <li v-for="scene in authorPreview.scenes" :key="scene.sceneId">
            <strong>{{ scene.title }}</strong>（{{ scene.sceneId }}）
            <span v-if="scene.isEnding" class="scenario-badge">
              结局 · {{ formatEndingOutcomeLabel(scene.endingOutcome) }}
            </span>
            <span v-if="scene.hasKeeperNotes" class="scenario-badge">含主持笔记（服务端私有）</span>
            <div v-if="scene.actions.length > 0" class="muted-copy">
              行动：
              <span v-for="action in scene.actions" :key="action.actionId" class="scenario-inline-item">
                {{ action.label }}（{{ formatSkillLabel(action.skillId) }}/{{ formatDifficultyLabel(action.difficulty) }}<template v-if="action.hasPrivateClueReward"> · 含隐藏线索</template>）
              </span>
            </div>
            <div v-if="scene.exits.length > 0" class="muted-copy">
              出口：
              <span v-for="exit in scene.exits" :key="exit.exitId" class="scenario-inline-item">
                {{ exit.label }} → {{ exit.targetSceneId }}<template v-if="exit.requiredPublicEventIds.length > 0">（需公开事件：{{ exit.requiredPublicEventIds.join('、') }}）</template>
              </span>
            </div>
          </li>
        </ul>
      </div>
    </div>
  </section>
</template>

<style scoped>
.scenario-selector-panel { padding: clamp(20px, 3.5vw, 32px); }
.scenario-catalog-list, .scenario-scene-summary-list { display: grid; gap: 12px; margin: 18px 0; padding: 0; list-style: none; }
.scenario-catalog-list li, .scenario-scene-summary-list li { border: 1px solid var(--line, #d6d5c9); border-radius: 10px; padding: 14px; }
.scenario-catalog-list li.selected { border-color: #1f6f78; background: #edf5f1; }
.scenario-item-header { display: flex; flex-wrap: wrap; justify-content: space-between; gap: 8px; }
.scenario-badge, .scenario-tag { display: inline-block; margin-left: 6px; border-radius: 999px; padding: 2px 8px; font-size: 12px; background: #e8f0ed; color: #16545b; }
.scenario-badge.pinned { background: #1f6f78; color: #ffffff; }
.scenario-hash { color: var(--muted, #647174); font: 11px "SFMono-Regular", Consolas, monospace; }
.scenario-meta-row { display: flex; flex-wrap: wrap; gap: 10px; margin-top: 8px; font-size: 13px; color: var(--muted, #647174); }
.scenario-item-actions, .scenario-import-actions { display: flex; flex-wrap: wrap; gap: 10px; margin-top: 12px; }
.scenario-item-actions button, .scenario-import-actions button { width: auto; margin-top: 0; }
.scenario-briefing-box, .scenario-author-preview { margin-top: 18px; border: 1px solid var(--line, #d6d5c9); border-radius: 10px; padding: 16px; background: #fffefa; }
.scenario-import-section { margin-top: 22px; border-top: 1px solid var(--line, #d6d5c9); padding-top: 18px; }
textarea { width: 100%; border: 1px solid var(--line, #d6d5c9); border-radius: 8px; padding: 12px; font-family: "SFMono-Regular", Consolas, monospace; font-size: 13px; background: #fffefa; }
.scenario-inline-item { margin-right: 10px; }
</style>

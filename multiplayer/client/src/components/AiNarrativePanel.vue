<script setup lang="ts">
import { computed, useId } from 'vue';
import type {
  AiNarrativeEntrySnapshot,
  AiNarrativeSafeStatus,
  AiNarrativeSnapshot,
} from '../contracts/narrative';

const props = withDefaults(
  defineProps<{
    snapshot?: AiNarrativeSnapshot | null;
    busy?: boolean;
    status?: AiNarrativeSafeStatus | null;
    isHost?: boolean;
  }>(),
  {
    snapshot: null,
    busy: false,
    status: null,
    isHost: false,
  },
);

const headingId = useId();

const orderedEntries = computed<readonly AiNarrativeEntrySnapshot[]>(() => {
  const entries = props.snapshot?.entries;
  if (!entries || entries.length === 0) {
    return [];
  }

  return [...entries].sort((left, right) => left.sequence - right.sequence);
});

const latestSequence = computed<number | null>(() => {
  if (orderedEntries.value.length === 0) {
    return null;
  }

  return orderedEntries.value[orderedEntries.value.length - 1].sequence;
});

const hasArchivedEarlierEntries = computed<boolean>(() =>
  orderedEntries.value.length > 0 && orderedEntries.value[0].sequence > 1,
);

const isPending = computed(() => props.busy || props.status === 'pending');

const safeStatusMessage = computed<string | null>(() => {
  if (!props.status || props.status === 'idle' || props.status === 'pending') {
    return null;
  }

  switch (props.status) {
    case 'unavailable':
      return 'AI 守秘人叙事暂不可用。';
    case 'stale':
      return '房间状态已变化，本次叙事已取消。';
    case 'rejected':
      return '模型响应未通过校验，无法显示叙事。';
    case 'failed':
      return '叙事未能完成，请稍后重试。';
    default:
      return '叙事暂不可用。';
  }
});

const safeStatusGuidance = computed<string | null>(() => {
  if (!props.status || props.status === 'idle' || props.status === 'pending') {
    return null;
  }

  switch (props.status) {
    case 'unavailable':
      return props.isHost === true
        ? '请检查房主 AI 模型配置与 API 密钥，并可先测试连接，确认可用后再手动发起生成。'
        : 'AI 叙事服务当前未就绪，请等待房主检查 AI 模型配置后再发起生成。';
    case 'stale':
      return '服务端游戏状态已更新，本次请求不会自动重放；请查看最新局势后重新提交行动或由房主重新生成。';
    case 'rejected':
      return props.isHost === true
        ? '服务端已拦截未通过安全校验的模型响应，游戏状态不受影响；可手动再次发起生成。'
        : '服务端已拦截未通过安全校验的模型响应，游戏状态不受影响；请等待房主重新发起生成。';
    case 'failed':
      return props.isHost === true
        ? '系统不会自动重试；请确认最新状态后，手动重新点击「生成守秘人叙事」。'
        : '系统不会自动重试，请等待房主确认状态后重新发起生成。';
    default:
      return null;
  }
});

const statusRole = computed(() =>
  props.status === 'failed' || props.status === 'rejected' ? 'alert' : 'status',
);

const statusToneClass = computed(() => {
  if (props.status === 'failed' || props.status === 'rejected') {
    return 'is-error';
  }
  return 'is-warning';
});
</script>

<template>
  <section
    class="card narrative-card"
    :aria-labelledby="headingId"
    :aria-busy="isPending ? 'true' : 'false'"
    data-testid="ai-narrative-panel"
  >
    <div class="section-heading narrative-panel-heading">
      <div>
        <p class="card-kicker">公开叙事 · AI 守秘人回应</p>
        <h2 :id="headingId">AI 守秘人叙事</h2>
      </div>
      <div class="narrative-heading-badges">
        <span class="narrative-scope-badge" data-testid="ai-narrative-public-badge">
          全员可见 · 仅公开结果
        </span>
        <span
          v-if="snapshot"
          class="revision-stamp"
          data-testid="ai-narrative-sequence"
        >
          序号 {{ snapshot.sequence }}
        </span>
      </div>
    </div>

    <div
      v-if="isPending"
      class="narrative-pending-box"
      role="status"
      aria-live="polite"
    >
      <p
        class="narrative-pending"
        data-testid="ai-narrative-pending"
      >
        <span class="narrative-pending-dot" aria-hidden="true" />
        守秘人正在生成叙事……
      </p>
      <p class="narrative-pending-note" data-testid="ai-narrative-pending-note">
        服务端正在等待模型返回并执行安全校验，完成后将一次性展示完整公开叙事。
      </p>
    </div>

    <div
      v-if="safeStatusMessage"
      class="narrative-status-box"
      :class="statusToneClass"
    >
      <p
        class="narrative-status"
        :role="statusRole"
        data-testid="ai-narrative-status"
      >
        {{ safeStatusMessage }}
      </p>
      <p
        v-if="safeStatusGuidance"
        class="narrative-status-guidance"
        data-testid="ai-narrative-status-guidance"
      >
        {{ safeStatusGuidance }}
      </p>
    </div>

    <p
      v-if="orderedEntries.length === 0"
      class="muted-copy narrative-empty"
      data-testid="ai-narrative-empty"
    >
      尚无公开叙事。待调查员提交公开行动并由房主发起生成后，AI 守秘人的公开回应将按时间顺序显示于此。
    </p>

    <div v-else class="narrative-timeline-wrap">
      <div class="narrative-timeline-summary" data-testid="ai-narrative-timeline-summary">
        <span>共 {{ orderedEntries.length }} 条公开叙事（按时间顺序）</span>
        <span v-if="hasArchivedEarlierEntries" class="narrative-archive-note" data-testid="ai-narrative-archive-note">
          更早记录已按上限归档，当前展示最近 {{ orderedEntries.length }} 条
        </span>
      </div>

      <ol
        class="narrative-list"
        aria-label="公开叙事记录"
        data-testid="ai-narrative-list"
      >
        <li
          v-for="entry in orderedEntries"
          :key="entry.sequence"
          class="narrative-entry"
          :class="{ 'narrative-entry--latest': entry.sequence === latestSequence }"
          :data-testid="`ai-narrative-entry-${entry.sequence}`"
        >
          <span class="narrative-timeline-marker" aria-hidden="true" />
          <article class="narrative-entry-card">
            <header class="narrative-meta">
              <div class="narrative-speaker-group">
                <span class="narrative-speaker-badge" data-testid="ai-narrative-entry-speaker">
                  AI 守秘人
                </span>
                <span class="narrative-result-tag">公开叙事</span>
                <span
                  v-if="entry.sequence === latestSequence"
                  class="narrative-latest-badge"
                  data-testid="ai-narrative-entry-latest"
                >
                  最新
                </span>
              </div>
              <div class="narrative-stamp-group">
                <span class="narrative-seq">#{{ entry.sequence }}</span>
                <span class="narrative-rev">游戏版本 {{ entry.baseRevision }}</span>
              </div>
            </header>
            <p
              class="narrative-text"
              style="white-space: pre-wrap"
              data-testid="ai-narrative-entry-text"
            >{{ entry.narrative }}</p>
          </article>
        </li>
      </ol>
    </div>
  </section>
</template>

<style scoped>
.narrative-card {
  margin-top: 0;
  padding: clamp(20px, 3.5vw, 30px);
}

.narrative-panel-heading {
  flex-wrap: wrap;
  gap: 12px;
}

.narrative-heading-badges {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.narrative-scope-badge {
  display: inline-flex;
  align-items: center;
  border: 1px solid #b9d3cd;
  border-radius: 999px;
  padding: 4px 10px;
  background: #edf5f1;
  color: var(--blue-dark, #16545b);
  font-size: 12px;
  font-weight: 700;
}

.narrative-pending-box {
  margin: 16px 0 0;
  border-left: 4px solid var(--blue, #1f6f78);
  border-radius: 6px;
  padding: 12px 14px;
  background: #e8f0ed;
}

.narrative-pending {
  display: flex;
  align-items: center;
  gap: 8px;
  margin: 0;
  color: var(--blue-dark, #16545b);
  font-size: 14px;
  font-weight: 700;
}

.narrative-pending-dot {
  width: 8px;
  height: 8px;
  flex: none;
  border-radius: 50%;
  background: var(--blue, #1f6f78);
  box-shadow: 0 0 0 3px rgb(31 111 120 / 20%);
  animation: narrative-pulse 1.6s ease-in-out infinite;
}

.narrative-pending-note {
  margin: 6px 0 0;
  color: var(--muted, #647174);
  font-size: 13px;
  line-height: 1.5;
}

.narrative-status-box {
  margin: 16px 0 0;
  border-left: 4px solid var(--orange, #ef8952);
  border-radius: 6px;
  padding: 12px 14px;
  background: #f8eadc;
}

.narrative-status-box.is-error {
  border-left-color: var(--red, #a33f3f);
  background: #f9e8e3;
}

.narrative-status {
  margin: 0;
  color: var(--ink, #202b2d);
  font-size: 14px;
  font-weight: 700;
}

.narrative-status-box.is-error .narrative-status {
  color: #7d3030;
}

.narrative-status-guidance {
  margin: 6px 0 0;
  color: var(--ink, #202b2d);
  font-size: 13px;
  line-height: 1.55;
}

.narrative-empty {
  margin: 18px 0 0;
  border: 1px dashed var(--line, #d6d5c9);
  border-radius: 10px;
  padding: 18px 16px;
  background: #faf7f0;
  font-size: 14px;
  line-height: 1.65;
}

.narrative-timeline-wrap {
  margin-top: 18px;
}

.narrative-timeline-summary {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  margin-bottom: 14px;
  color: var(--muted, #647174);
  font-size: 12px;
  font-weight: 600;
}

.narrative-archive-note {
  color: var(--blue-dark, #16545b);
}

.narrative-list {
  position: relative;
  display: grid;
  gap: 14px;
  margin: 0;
  padding: 2px 4px 2px 20px;
  list-style: none;
  max-height: min(68vh, 680px);
  overflow-y: auto;
}

.narrative-list::before {
  content: '';
  position: absolute;
  top: 14px;
  bottom: 14px;
  left: 6px;
  width: 2px;
  background: var(--line, #d6d5c9);
}

.narrative-entry {
  position: relative;
}

.narrative-timeline-marker {
  position: absolute;
  top: 18px;
  left: -19px;
  width: 10px;
  height: 10px;
  border: 2px solid var(--paper, #fffdf8);
  border-radius: 50%;
  background: var(--muted, #647174);
  box-shadow: 0 0 0 2px var(--line, #d6d5c9);
}

.narrative-entry--latest .narrative-timeline-marker {
  background: var(--blue, #1f6f78);
  box-shadow: 0 0 0 3px #d8e7e2;
}

.narrative-entry-card {
  border: 1px solid var(--line, #d6d5c9);
  border-radius: 10px;
  padding: 14px 16px;
  background: #fffefa;
}

.narrative-entry--latest .narrative-entry-card {
  border-color: #9ec0b9;
  background: #fcfef9;
  box-shadow: 0 6px 18px rgb(31 111 120 / 7%);
}

.narrative-meta {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 8px 12px;
  margin-bottom: 10px;
  padding-bottom: 8px;
  border-bottom: 1px solid #ece9de;
}

.narrative-speaker-group,
.narrative-stamp-group {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px 8px;
}

.narrative-speaker-badge {
  display: inline-flex;
  align-items: center;
  border-radius: 6px;
  padding: 2px 8px;
  background: #e8f0ed;
  color: var(--blue-dark, #16545b);
  font-size: 12px;
  font-weight: 700;
}

.narrative-result-tag {
  color: var(--muted, #647174);
  font-size: 12px;
  font-weight: 600;
}

.narrative-latest-badge {
  display: inline-flex;
  align-items: center;
  border-radius: 999px;
  padding: 2px 8px;
  background: var(--blue, #1f6f78);
  color: #ffffff;
  font-size: 11px;
  font-weight: 700;
}

.narrative-stamp-group {
  color: var(--muted, #647174);
  font: 600 11px/1.2 "SFMono-Regular", Consolas, monospace;
  letter-spacing: 0.06em;
}

.narrative-text {
  margin: 0;
  max-width: 68ch;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
  word-break: break-word;
  color: var(--ink, #202b2d);
  font-size: 15px;
  line-height: 1.75;
}

@keyframes narrative-pulse {
  0%, 100% {
    opacity: 1;
    transform: scale(1);
  }
  50% {
    opacity: 0.45;
    transform: scale(0.88);
  }
}

@media (max-width: 920px) {
  .narrative-list {
    max-height: none;
    overflow-y: visible;
    padding-left: 18px;
  }

  .narrative-timeline-marker {
    left: -17px;
  }
}

@media (prefers-reduced-motion: reduce) {
  .narrative-pending-dot {
    animation: none;
  }
}
</style>

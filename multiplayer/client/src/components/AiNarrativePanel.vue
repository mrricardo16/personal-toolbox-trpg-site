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
  }>(),
  {
    snapshot: null,
    busy: false,
    status: null,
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

const isPending = computed(() => props.busy || props.status === 'pending');

const safeStatusMessage = computed<string | null>(() => {
  if (!props.status || props.status === 'idle' || props.status === 'pending') {
    return null;
  }

  switch (props.status) {
    case 'unavailable':
      return 'AI Keeper narration is currently unavailable.';
    case 'stale':
      return 'Narration was skipped because the room state changed.';
    case 'rejected':
      return 'Narration could not be displayed because the response was rejected.';
    case 'failed':
      return 'Narration could not be completed. Try again later.';
    default:
      return 'Narration is temporarily unavailable.';
  }
});

const statusRole = computed(() =>
  props.status === 'failed' || props.status === 'rejected' ? 'alert' : 'status',
);
</script>

<template>
  <section
    class="card narrative-card"
    :aria-labelledby="headingId"
    :aria-busy="isPending ? 'true' : 'false'"
    data-testid="ai-narrative-panel"
  >
    <div class="section-heading">
      <div>
        <p class="card-kicker">PUBLIC NARRATION</p>
        <h2 :id="headingId">AI Keeper narration</h2>
      </div>
      <span
        v-if="snapshot"
        class="revision-stamp"
        data-testid="ai-narrative-sequence"
      >
        SEQ {{ snapshot.sequence }}
      </span>
    </div>

    <p
      v-if="isPending"
      class="narrative-pending"
      role="status"
      aria-live="polite"
      data-testid="ai-narrative-pending"
    >
      Keeper narration is being prepared...
    </p>

    <p
      v-if="safeStatusMessage"
      class="narrative-status"
      :role="statusRole"
      data-testid="ai-narrative-status"
    >
      {{ safeStatusMessage }}
    </p>

    <p
      v-if="orderedEntries.length === 0"
      class="muted-copy narrative-empty"
      data-testid="ai-narrative-empty"
    >
      No public Keeper narration yet.
    </p>

    <ol
      v-else
      class="narrative-list"
      aria-label="Public Keeper narration entries"
      data-testid="ai-narrative-list"
    >
      <li
        v-for="entry in orderedEntries"
        :key="entry.sequence"
        class="narrative-entry"
        :data-testid="`ai-narrative-entry-${entry.sequence}`"
      >
        <div class="narrative-meta">
          <span class="narrative-seq">#{{ entry.sequence }}</span>
          <span class="narrative-rev">Rev {{ entry.baseRevision }}</span>
        </div>
        <p
          class="narrative-text"
          style="white-space: pre-wrap"
          data-testid="ai-narrative-entry-text"
        >{{ entry.narrative }}</p>
      </li>
    </ol>
  </section>
</template>

<style scoped>
.narrative-card {
  margin-top: 24px;
  padding: clamp(22px, 4vw, 34px);
}

.narrative-pending {
  margin: 16px 0 0;
  border-left: 4px solid var(--blue, #1f6f78);
  border-radius: 4px;
  padding: 10px 14px;
  color: var(--blue-dark, #16545b);
  background: #e8f0ed;
  font-size: 14px;
}

.narrative-status {
  margin: 16px 0 0;
  border-left: 4px solid var(--orange, #ef8952);
  border-radius: 4px;
  padding: 10px 14px;
  color: var(--ink, #202b2d);
  background: #f8eadc;
  font-size: 14px;
}

.narrative-empty {
  margin: 18px 0 0;
  font-size: 14px;
}

.narrative-list {
  display: grid;
  gap: 12px;
  margin: 20px 0 0;
  padding: 0;
  list-style: none;
}

.narrative-entry {
  border: 1px solid var(--line, #d6d5c9);
  border-radius: 9px;
  padding: 14px 16px;
  background: #fffefa;
}

.narrative-meta {
  display: flex;
  justify-content: space-between;
  gap: 12px;
  margin-bottom: 8px;
  color: var(--muted, #647174);
  font: 600 11px/1.2 "SFMono-Regular", Consolas, monospace;
  letter-spacing: 0.08em;
}

.narrative-text {
  margin: 0;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
  word-break: break-word;
  color: var(--ink, #202b2d);
  font-size: 15px;
  line-height: 1.6;
}
</style>

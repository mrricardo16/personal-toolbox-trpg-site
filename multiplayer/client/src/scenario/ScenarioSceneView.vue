<script setup lang="ts">
import {
  formatDifficultyLabel,
  formatEndingOutcomeLabel,
  formatSkillLabel,
  shortHash,
  type ScenarioViewerProjection,
} from './contracts';

withDefaults(
  defineProps<{
    projection: ScenarioViewerProjection | null;
    busy?: boolean;
    errorMessage?: string;
  }>(),
  {
    busy: false,
    errorMessage: '',
  },
);

const emit = defineEmits<{
  attemptAction: [actionId: string];
  travelExit: [exitId: string];
}>();
</script>

<template>
  <section class="card scenario-scene-view" data-testid="scenario-scene-view">
    <div v-if="!projection" class="muted-copy" data-testid="scenario-scene-empty">
      当前尚未载入剧本场景投影。
    </div>

    <template v-else>
      <div class="section-heading">
        <div>
          <p class="card-kicker">
            {{ projection.scenarioTitle }} · v{{ projection.scenarioRef.version }} · {{ shortHash(projection.scenarioRef.contentSha256) }}
          </p>
          <h2 data-testid="scenario-current-title">{{ projection.currentScene.title }}</h2>
        </div>
        <span class="revision-stamp" data-testid="scenario-progression-stamp">
          进度 R{{ projection.progressionRevision }} · 切换 {{ projection.transitionCount }} 次
        </span>
      </div>

      <p v-if="errorMessage" class="error-banner" role="alert" data-testid="scenario-scene-error">
        {{ errorMessage }}
      </p>

      <div
        v-if="projection.currentScene.isEnding"
        class="scenario-ending-banner"
        :class="`outcome-${projection.currentScene.endingOutcome ?? 'resolved'}`"
        data-testid="scenario-ending-banner"
      >
        <strong>结局已达成 · {{ formatEndingOutcomeLabel(projection.currentScene.endingOutcome) }}</strong>
        <p v-if="projection.currentScene.endingSummary">
          {{ projection.currentScene.endingSummary }}
        </p>
      </div>

      <p class="scenario-public-description" data-testid="scenario-public-description">
        {{ projection.currentScene.publicDescription }}
      </p>

      <div
        v-if="projection.currentScene.npcs.length > 0"
        class="scenario-block"
        data-testid="scenario-npcs"
      >
        <h3>在场人物</h3>
        <ul class="scenario-list">
          <li v-for="npc in projection.currentScene.npcs" :key="npc.npcId" :data-testid="`scenario-npc-${npc.npcId}`">
            <strong>{{ npc.name }}</strong>
            <span v-if="npc.attitude" class="scenario-badge">{{ npc.attitude }}</span>
            <p class="muted-copy">{{ npc.publicDescriptor }}</p>
          </li>
        </ul>
      </div>

      <div
        v-if="projection.triggeredPublicEvents.length > 0"
        class="scenario-block"
        data-testid="scenario-public-events"
      >
        <h3>已发生的公开进展</h3>
        <ul class="scenario-list">
          <li v-for="eventItem in projection.triggeredPublicEvents" :key="eventItem.eventId">
            <strong>{{ eventItem.label }}</strong>：{{ eventItem.publicSummary }}
          </li>
        </ul>
      </div>

      <div
        v-if="!projection.currentScene.isEnding"
        class="scenario-block"
        data-testid="scenario-actions-block"
      >
        <h3>可执行调查行动</h3>
        <p v-if="projection.availableActions.length === 0" class="muted-copy" data-testid="scenario-no-actions">
          当前场景暂无可执行的调查行动。
        </p>
        <div v-else class="scenario-button-row">
          <button
            v-for="action in projection.availableActions"
            :key="action.actionId"
            type="button"
            class="secondary-button"
            :disabled="busy"
            :data-testid="`scenario-action-${action.actionId}`"
            @click="emit('attemptAction', action.actionId)"
          >
            {{ action.label }}（{{ formatSkillLabel(action.skillId) }} · {{ formatDifficultyLabel(action.difficulty) }}）
          </button>
        </div>
      </div>

      <div
        v-if="!projection.currentScene.isEnding"
        class="scenario-block"
        data-testid="scenario-exits-block"
      >
        <h3>可前往出口</h3>
        <p v-if="projection.availableExits.length === 0" class="muted-copy" data-testid="scenario-no-exits">
          当前暂无可用出口。
        </p>
        <div v-else class="scenario-button-row">
          <button
            v-for="exit in projection.availableExits"
            :key="exit.exitId"
            type="button"
            class="primary-button"
            :disabled="busy"
            :data-testid="`scenario-exit-${exit.exitId}`"
            @click="emit('travelExit', exit.exitId)"
          >
            {{ exit.label }}
          </button>
        </div>
      </div>

      <div
        v-if="projection.viewerLastAttempt"
        class="scenario-block"
        data-testid="scenario-last-attempt"
      >
        <h3>你最近的调查检定</h3>
        <p>
          {{ projection.viewerLastAttempt.actionLabel }}（{{ formatSkillLabel(projection.viewerLastAttempt.skillId) }} ·
          {{ formatDifficultyLabel(projection.viewerLastAttempt.difficulty) }}）：
          目标 {{ projection.viewerLastAttempt.target }}，掷骰 {{ projection.viewerLastAttempt.roll }}，
          结果：{{ projection.viewerLastAttempt.passed ? '通过' : '未通过' }}（{{ projection.viewerLastAttempt.successLevel }}）
        </p>
      </div>

      <div class="scenario-block" data-testid="scenario-private-clues">
        <h3>你掌握的私密线索（仅你可见）</h3>
        <p v-if="projection.viewerDiscoveredClues.length === 0" class="muted-copy">
          尚未发现任何私密线索。
        </p>
        <ul v-else class="scenario-list">
          <li
            v-for="clue in projection.viewerDiscoveredClues"
            :key="clue.clueId"
            :data-testid="`scenario-clue-${clue.clueId}`"
          >
            <strong>{{ clue.title }}</strong>
            <p>{{ clue.text }}</p>
          </li>
        </ul>
      </div>
    </template>
  </section>
</template>

<style scoped>
.scenario-scene-view { padding: clamp(20px, 3.5vw, 32px); }
.scenario-public-description { margin-top: 16px; white-space: pre-line; }
.scenario-block { margin-top: 18px; border-top: 1px solid var(--line, #d6d5c9); padding-top: 14px; }
.scenario-list { display: grid; gap: 10px; margin: 10px 0 0; padding: 0; list-style: none; }
.scenario-list li { border: 1px solid var(--line, #d6d5c9); border-radius: 8px; padding: 12px; background: #fffefa; }
.scenario-button-row { display: flex; flex-wrap: wrap; gap: 10px; margin-top: 10px; }
.scenario-button-row button { width: auto; margin-top: 0; }
.scenario-badge { display: inline-block; margin-left: 8px; border-radius: 999px; padding: 2px 8px; font-size: 12px; background: #e8f0ed; color: #16545b; }
.scenario-ending-banner { margin-top: 14px; border-left: 4px solid #1f6f78; border-radius: 6px; padding: 12px 14px; background: #edf5f1; }
.scenario-ending-banner.outcome-failure { border-left-color: #a33f3f; background: #f9e8e3; }
</style>

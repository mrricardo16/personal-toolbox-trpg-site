export const SCENARIO_SCHEMA_VERSION = 1;
export const MAX_SCENARIO_IMPORT_BYTES = 512 * 1024;

export interface ScenarioRef {
  scenarioId: string;
  version: number;
  contentSha256: string;
}

export interface ScenarioMetadataSnapshot {
  era: string | null;
  difficulty: string | null;
  themes: string[];
  estimatedMinutes: number | null;
  recommendedSkills: string[];
}

export interface ScenarioBriefingSnapshot {
  subtitle: string | null;
  era: string | null;
  playerRole: string;
  premise: string;
  knownFacts: string[];
  objectives: string[];
  opening: string;
  contentNote: string | null;
}

export interface ScenarioPublicSummary {
  ref: ScenarioRef;
  schemaVersion: number;
  title: string;
  system: string;
  metadata: ScenarioMetadataSnapshot;
  briefing: ScenarioBriefingSnapshot;
  sceneCount: number;
  endingCount: number;
}

export interface RoomScenarioCatalogSnapshot {
  catalog: ScenarioPublicSummary[];
  pinned: ScenarioPublicSummary | null;
}

export interface ScenarioAuthorActionSummary {
  actionId: string;
  label: string;
  skillId: string;
  runtimeCheckKey: string;
  difficulty: 'regular' | 'hard' | 'extreme' | string;
  hasPrivateClueReward: boolean;
  grantsPublicEventId: string | null;
}

export interface ScenarioAuthorExitSummary {
  exitId: string;
  label: string;
  targetSceneId: string;
  requiredPublicEventIds: string[];
}

export interface ScenarioAuthorNpcSummary {
  npcId: string;
  name: string;
  publicDescriptor: string;
  attitude: string | null;
  hasKeeperNotes: boolean;
}

export interface ScenarioAuthorSceneSummary {
  sceneId: string;
  title: string;
  isEnding: boolean;
  endingOutcome: 'resolved' | 'partial' | 'failure' | string | null;
  hasKeeperNotes: boolean;
  actions: ScenarioAuthorActionSummary[];
  exits: ScenarioAuthorExitSummary[];
  npcs: ScenarioAuthorNpcSummary[];
}

export interface ScenarioAuthorImportPreview {
  ref: ScenarioRef;
  schemaVersion: number;
  wasAlreadyPresent: boolean;
  title: string;
  system: string;
  initialSceneId: string;
  hasKeeperGuide: boolean;
  metadata: ScenarioMetadataSnapshot;
  briefing: ScenarioBriefingSnapshot;
  sceneCount: number;
  endingCount: number;
  actionCount: number;
  exitCount: number;
  publicEventCount: number;
  privateClueCount: number;
  scenes: ScenarioAuthorSceneSummary[];
}

export interface ScenarioViewerNpcSnapshot {
  npcId: string;
  name: string;
  publicDescriptor: string;
  attitude: string | null;
}

export interface ScenarioViewerActionSnapshot {
  actionId: string;
  label: string;
  skillId: string;
  runtimeCheckKey: string;
  difficulty: 'regular' | 'hard' | 'extreme' | string;
}

export interface ScenarioViewerExitSnapshot {
  exitId: string;
  label: string;
  targetSceneId: string;
}

export interface ScenarioPublicEventSnapshot {
  eventId: string;
  label: string;
  publicSummary: string;
}

export interface ScenarioViewerClueSnapshot {
  clueId: string;
  sceneId: string;
  title: string;
  text: string;
  sourceCheckId: string;
}

export interface ScenarioViewerAttemptSnapshot {
  sceneId: string;
  actionId: string;
  actionLabel: string;
  characterId: string;
  checkId: string;
  skillId: string;
  runtimeCheckKey: string;
  difficulty: string;
  target: number;
  roll: number;
  successLevel: string;
  passed: boolean;
  progressionRevision: number;
}

export interface ScenarioViewerSceneSnapshot {
  sceneId: string;
  title: string;
  publicDescription: string;
  isEnding: boolean;
  endingOutcome: 'resolved' | 'partial' | 'failure' | string | null;
  endingSummary: string | null;
  npcs: ScenarioViewerNpcSnapshot[];
}

export interface ScenarioViewerProjection {
  scenarioRef: ScenarioRef;
  scenarioTitle: string;
  briefing: ScenarioBriefingSnapshot;
  progressionRevision: number;
  transitionCount: number;
  currentScene: ScenarioViewerSceneSnapshot;
  availableActions: ScenarioViewerActionSnapshot[];
  availableExits: ScenarioViewerExitSnapshot[];
  triggeredPublicEvents: ScenarioPublicEventSnapshot[];
  viewerLastAttempt: ScenarioViewerAttemptSnapshot | null;
  viewerDiscoveredClues: ScenarioViewerClueSnapshot[];
}

export type ScenarioErrorCode =
  | 'unauthorized'
  | 'host_required'
  | 'validation_failed'
  | 'payload_too_large'
  | 'malformed_json'
  | 'duplicate_property'
  | 'unknown_property'
  | 'version_conflict'
  | 'catalog_capacity_reached'
  | 'scenario_not_found'
  | 'content_hash_mismatch'
  | 'room_already_pinned'
  | 'fail_forward_path_missing'
  | 'unreachable_scene'
  | 'non_terminal_dead_end'
  | 'stale_progression_revision'
  | 'exit_not_available'
  | 'already_attempted'
  | 'scenario_already_ended'
  | 'invalid_scenario_ref'
  | 'scenario_selection_closed'
  | 'request_failed';

const SAFE_ERROR_MESSAGES: Readonly<Record<ScenarioErrorCode, string>> = {
  unauthorized: '身份认证失败或您不是当前房间成员。',
  host_required: '仅房主可执行剧本导入或选定操作。',
  validation_failed: '剧本 JSON 未通过服务端严格校验，请检查字段、引用或图结构。',
  payload_too_large: '剧本 JSON 超过 512 KiB 大小限制。',
  malformed_json: '剧本内容不是合法的严格 JSON 对象。',
  duplicate_property: '剧本 JSON 存在重复键名，已被拒绝。',
  unknown_property: '剧本 JSON 包含未声明字段，已被拒绝。',
  version_conflict: '相同剧本 ID 与版本号已存在但内容哈希不一致，请递增版本号后重试。',
  catalog_capacity_reached: '服务端剧本目录已达上限，无法继续导入。',
  scenario_not_found: '服务端目录中不存在指定的剧本版本。',
  content_hash_mismatch: '剧本内容哈希与服务端记录不一致，已拒绝选定。',
  room_already_pinned: '当前房间已锁定剧本版本，不能静默替换。',
  fail_forward_path_missing: '剧本缺少无条件到达结局的失败前进路线，已被拒绝。',
  unreachable_scene: '剧本包含无法从初始场景到达的孤立场景，已被拒绝。',
  non_terminal_dead_end: '剧本包含无法到达任何结局的非结局死路，已被拒绝。',
  stale_progression_revision: '场景进度已变化，请刷新当前画面后重试。',
  exit_not_available: '当前出口不可用或前提事件尚未达成。',
  already_attempted: '你已在当前场景尝试过该调查行动。',
  scenario_already_ended: '当前剧本已抵达结局，无法继续行动。',
  invalid_scenario_ref: '剧本版本标识无效。',
  scenario_selection_closed: '游戏已初始化，无法更改剧本。',
  request_failed: '剧本服务请求失败，请稍后重试。',
};

const DIFFICULTY_LABELS: Readonly<Record<string, string>> = {
  regular: '普通',
  hard: '困难',
  extreme: '极难',
};

const OUTCOME_LABELS: Readonly<Record<string, string>> = {
  resolved: '完整解决',
  partial: '阶段收束',
  failure: '失败撤离',
};

const SKILL_LABELS: Readonly<Record<string, string>> = {
  spot_hidden: '侦查',
  spotHidden: '侦查',
  library_use: '图书馆使用',
  psychology: '心理学',
  listen: '聆听',
  mechanical_repair: '机械维修',
  electrical_repair: '电气维修',
  persuade: '说服',
  charm: '魅惑',
  fast_talk: '话术',
  intimidate: '恐吓',
  locksmith: '锁匠',
  medicine: '医学',
  first_aid: '急救',
  occult: '神秘学',
  history: '历史',
  law: '法律',
  navigate: '导航',
  stealth: '潜行',
  track: '追踪',
};

export class ScenarioClientError extends Error {
  constructor(
    public readonly code: ScenarioErrorCode,
    public readonly detailPath?: string,
  ) {
    super(SAFE_ERROR_MESSAGES[code]);
    this.name = 'ScenarioClientError';
  }
}

export interface ScenarioAdapterClient {
  previewImport(rawJson: string): Promise<ScenarioAuthorImportPreview>;
  importScenario(rawJson: string): Promise<ScenarioAuthorImportPreview>;
  selectScenario(ref: ScenarioRef): Promise<ScenarioPublicSummary>;
}

const SCENARIO_ID_PATTERN = /^[A-Za-z0-9_-]{1,80}$/;
const SHA256_HEX_PATTERN = /^[0-9a-f]{64}$/;

export function isValidScenarioRef(value: unknown): value is ScenarioRef {
  if (typeof value !== 'object' || value === null) return false;
  const candidate = value as Record<string, unknown>;
  return typeof candidate.scenarioId === 'string'
    && SCENARIO_ID_PATTERN.test(candidate.scenarioId)
    && typeof candidate.version === 'number'
    && Number.isInteger(candidate.version)
    && candidate.version >= 1
    && typeof candidate.contentSha256 === 'string'
    && SHA256_HEX_PATTERN.test(candidate.contentSha256);
}

export function measureUtf8Bytes(text: string): number {
  return new TextEncoder().encode(text).byteLength;
}

/**
 * Lightweight client-side draft pre-check only.
 * Never claims authority and never parses or exposes hidden scenario fields.
 */
export function validateImportDraft(rawJson: string): { valid: boolean; errorMessage: string | null } {
  if (!rawJson || !rawJson.trim()) {
    return { valid: false, errorMessage: '请先输入或载入剧本 JSON 内容。' };
  }

  if (measureUtf8Bytes(rawJson) > MAX_SCENARIO_IMPORT_BYTES) {
    return { valid: false, errorMessage: SAFE_ERROR_MESSAGES.payload_too_large };
  }

  try {
    const parsed: unknown = JSON.parse(rawJson);
    if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) {
      return { valid: false, errorMessage: SAFE_ERROR_MESSAGES.malformed_json };
    }
  } catch {
    return { valid: false, errorMessage: SAFE_ERROR_MESSAGES.malformed_json };
  }

  return { valid: true, errorMessage: null };
}

export function isScenarioErrorCode(value: unknown): value is ScenarioErrorCode {
  return typeof value === 'string' && Object.hasOwn(SAFE_ERROR_MESSAGES, value);
}

export function formatScenarioErrorMessage(error: unknown): string {
  if (error instanceof ScenarioClientError) {
    const base = SAFE_ERROR_MESSAGES[error.code] ?? SAFE_ERROR_MESSAGES.request_failed;
    return error.detailPath ? `${base}（字段：${error.detailPath}）` : base;
  }

  if (typeof error === 'object' && error !== null && 'serverCode' in error && isScenarioErrorCode(error.serverCode)) {
    return SAFE_ERROR_MESSAGES[error.serverCode];
  }

  if (typeof error === 'object' && error !== null && 'code' in error) {
    const code = (error as { code?: unknown }).code;
    if (typeof code === 'string' && Object.hasOwn(SAFE_ERROR_MESSAGES, code)) {
      return SAFE_ERROR_MESSAGES[code as ScenarioErrorCode];
    }
  }

  return SAFE_ERROR_MESSAGES.request_failed;
}

export function formatDifficultyLabel(difficulty: string): string {
  return Object.hasOwn(DIFFICULTY_LABELS, difficulty) ? DIFFICULTY_LABELS[difficulty]! : difficulty;
}

export function formatEndingOutcomeLabel(outcome: string | null | undefined): string {
  if (!outcome) return '结局';
  return Object.hasOwn(OUTCOME_LABELS, outcome) ? OUTCOME_LABELS[outcome]! : outcome;
}

export function formatSkillLabel(skillId: string): string {
  return Object.hasOwn(SKILL_LABELS, skillId) ? SKILL_LABELS[skillId]! : skillId;
}

export function shortHash(sha256: string): string {
  return sha256.length >= 12 ? sha256.slice(0, 12) : sha256;
}

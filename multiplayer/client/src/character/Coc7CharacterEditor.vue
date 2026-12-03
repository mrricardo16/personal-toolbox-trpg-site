<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue';
import {
  CHARACTER_SHEET_SCHEMA_VERSION,
  CHARACTER_SHEET_SYSTEM,
  type CharacterCreationServiceAdapter,
  type CharacterSheetDraftV1,
  type CharacterValidationIssue,
  type Coc5CandidateSet,
  type Coc5RollTicketSnapshot,
  type Coc7AttributeKey,
  type Coc7Attributes,
  type Coc7HouseRules,
  type CreationMethod,
  type LuckRollTicketSnapshot,
  type SkillAllocationDraft,
  type ValidatedCharacterSheetV1,
} from './contracts';
import {
  COC7_AGE_MAX,
  COC7_AGE_MIN,
  COC7_ATTRIBUTE_DEFINITIONS,
  COC7_CREDIT_RATING_ID,
  COC7_DEFAULT_HOUSE_RULES,
  COC7_FREE_CHOICE_SKILL_IDS,
  COC7_LUCK_MAX,
  COC7_LUCK_MIN,
  COC7_LUCK_STEP,
  COC7_MAX_BACKGROUND_LENGTH,
  COC7_MAX_NAME_LENGTH,
  COC7_OCCUPATIONS,
  COC7_OCCUPATION_MAP,
  COC7_POINT_BUY_SAMPLE,
  COC7_POINT_BUY_STEP,
  COC7_POINT_BUY_TOTAL,
  COC7_SKILL_CATEGORIES,
  COC7_SKILL_DEFINITIONS,
  COC7_SKILL_MAP,
  buildAutoAllocatedSkillMap,
  buildDefaultOccupationChoices,
  calculateCoc7InterestPoints,
  calculateCoc7OccupationPoints,
  computeCoc7DerivedPreview,
  getCoc7AttributeTotal,
  getCoc7OccupationSkillIds,
  getCoc7SkillBase,
  type SkillPointPair,
} from './catalog';
import { exportCharacterDraftJson, importCharacterDraftJson } from './draftCodec';

const props = withDefaults(defineProps<{
  adapter: CharacterCreationServiceAdapter;
  houseRules?: Coc7HouseRules;
  initialDraft?: CharacterSheetDraftV1 | null;
}>(), {
  houseRules: () => COC7_DEFAULT_HOUSE_RULES,
  initialDraft: null,
});

const emit = defineEmits<{
  validated: [sheet: ValidatedCharacterSheetV1];
  exported: [json: string];
}>();

function createBlankAllocationMap(): Record<string, SkillPointPair> {
  const map: Record<string, SkillPointPair> = {};
  for (const def of COC7_SKILL_DEFINITIONS) {
    map[def.id] = { occupationPoints: 0, interestPoints: 0 };
  }
  return map;
}

const defaultOccupation = COC7_OCCUPATION_MAP.private_investigator;

const name = ref('');
const age = ref(28);
const background = ref('');
const creationMethod = ref<CreationMethod>('coc5');
const occupationId = ref(defaultOccupation.id);
const occupationFormulaId = ref(defaultOccupation.formulas[0].id);
const occupationChoices = ref<string[]>(buildDefaultOccupationChoices(defaultOccupation));

const attributes = reactive<Coc7Attributes>({
  str: 50,
  con: 50,
  siz: 60,
  dex: 50,
  app: 50,
  int: 60,
  pow: 60,
  edu: 70,
});
const luck = ref(50);

const allocationMap = reactive<Record<string, SkillPointPair>>(createBlankAllocationMap());

// Server-issued roll ticket state (client never generates RNG).
const coc5Ticket = ref<Coc5RollTicketSnapshot | null>(null);
const selectedCandidateIndex = ref<number | null>(null);
const luckTicket = ref<LuckRollTicketSnapshot | null>(null);

const skillFilter = ref('');
const skillCategory = ref('all');

const busyAction = ref<'none' | 'roll_coc5' | 'roll_luck' | 'submit'>('none');
const noticeText = ref('');
const noticeTone = ref<'info' | 'warn' | 'good'>('info');
const serverErrors = ref<readonly CharacterValidationIssue[]>([]);
const validatedSheet = ref<ValidatedCharacterSheetV1 | null>(null);

const importJsonInput = ref('');
const exportedJsonOutput = ref('');
const importError = ref('');
const importWarnings = ref<readonly string[]>([]);

const activeHouseRules = computed<Coc7HouseRules>(() => ({
  occupationSkillCap: props.houseRules?.occupationSkillCap ?? COC7_DEFAULT_HOUSE_RULES.occupationSkillCap,
  nonOccupationSkillCap: props.houseRules?.nonOccupationSkillCap ?? COC7_DEFAULT_HOUSE_RULES.nonOccupationSkillCap,
}));

const currentOccupation = computed(
  () => COC7_OCCUPATION_MAP[occupationId.value] ?? COC7_OCCUPATION_MAP.custom,
);

const attributeTotal = computed(() => getCoc7AttributeTotal(attributes));
const derivedPreview = computed(() => computeCoc7DerivedPreview(attributes));
const pointBuyDelta = computed(() => COC7_POINT_BUY_TOTAL - attributeTotal.value);

const occupationSkillIds = computed(() =>
  getCoc7OccupationSkillIds(currentOccupation.value, occupationChoices.value),
);
const occupationSkillSet = computed(() => new Set(occupationSkillIds.value));

const occupationPointsTotal = computed(() =>
  calculateCoc7OccupationPoints(currentOccupation.value, occupationFormulaId.value, attributes),
);
const interestPointsTotal = computed(() => calculateCoc7InterestPoints(attributes));

interface ChoiceSlotDescriptor {
  index: number;
  label: string;
  options: readonly string[];
  kind: 'group' | 'free';
}

const choiceSlots = computed<ChoiceSlotDescriptor[]>(() => {
  const occ = currentOccupation.value;
  const slots: ChoiceSlotDescriptor[] = [];
  let cursor = 0;
  for (const group of occ.choiceGroups) {
    for (let slot = 0; slot < group.choose; slot++) {
      slots.push({
        index: cursor++,
        label: group.choose > 1 ? `${group.label} (${slot + 1}/${group.choose})` : group.label,
        options: group.skills,
        kind: 'group',
      });
    }
  }
  for (let slot = 0; slot < occ.freeSkills; slot++) {
    slots.push({
      index: cursor++,
      label: `自由职业技能 ${slot + 1}/${occ.freeSkills}`,
      options: COC7_FREE_CHOICE_SKILL_IDS,
      kind: 'free',
    });
  }
  return slots;
});

const hasDuplicateOccupationChoices = computed(() => {
  const combined = [...currentOccupation.value.fixedSkills, ...occupationChoices.value];
  return new Set(combined).size !== combined.length;
});

interface SkillRowViewModel {
  id: string;
  name: string;
  category: string;
  locked: boolean;
  isOccupation: boolean;
  base: number;
  occupationPoints: number;
  interestPoints: number;
  finalValue: number;
  hardTarget: number;
  extremeTarget: number;
  cap: number;
  invalid: boolean;
  visible: boolean;
}

const skillRows = computed<SkillRowViewModel[]>(() => {
  const occSet = occupationSkillSet.value;
  const query = skillFilter.value.trim().toLowerCase();
  const category = skillCategory.value;
  const occCap = activeHouseRules.value.occupationSkillCap;
  const nonOccCap = activeHouseRules.value.nonOccupationSkillCap;

  return COC7_SKILL_DEFINITIONS.map((def) => {
    const base = getCoc7SkillBase(def.id, attributes);
    const isOccupation = occSet.has(def.id);
    const pair = allocationMap[def.id] ?? { occupationPoints: 0, interestPoints: 0 };
    const op = Math.trunc(Number(pair.occupationPoints || 0));
    const ip = Math.trunc(Number(pair.interestPoints || 0));
    const cap = Math.max(base, isOccupation ? occCap : nonOccCap);
    const finalValue = base + op + ip;
    const locked = Boolean(def.locked);
    const invalid = (locked && (op > 0 || ip > 0))
      || (!isOccupation && op > 0)
      || op < 0
      || ip < 0
      || finalValue > cap;
    const visible = (category === 'all' || def.category === category)
      && (!query || def.name.toLowerCase().includes(query) || def.id.toLowerCase().includes(query));

    return {
      id: def.id,
      name: def.name,
      category: def.category,
      locked,
      isOccupation,
      base,
      occupationPoints: op,
      interestPoints: ip,
      finalValue,
      hardTarget: Math.floor(finalValue / 2),
      extremeTarget: Math.floor(finalValue / 5),
      cap,
      invalid,
      visible,
    };
  });
});

const visibleSkillRows = computed(() => skillRows.value.filter((row) => row.visible));

const occupationPointsSpent = computed(() =>
  skillRows.value.reduce((sum, row) => sum + row.occupationPoints, 0),
);
const interestPointsSpent = computed(() =>
  skillRows.value.reduce((sum, row) => sum + row.interestPoints, 0),
);
const occupationRemaining = computed(() => occupationPointsTotal.value - occupationPointsSpent.value);
const interestRemaining = computed(() => interestPointsTotal.value - interestPointsSpent.value);

const creditRatingValue = computed(
  () => skillRows.value.find((row) => row.id === COC7_CREDIT_RATING_ID)?.finalValue ?? 0,
);
const creditValid = computed(() => {
  const [min, max] = currentOccupation.value.credit;
  return creditRatingValue.value >= min && creditRatingValue.value <= max;
});
const invalidRowCount = computed(() => skillRows.value.filter((row) => row.invalid).length);

const attributesLockedByServerRoll = computed(() => creationMethod.value === 'coc5');
const luckLockedByServerRoll = computed(() =>
  creationMethod.value === 'coc5' || luckTicket.value !== null,
);

function setNotice(message: string, tone: 'info' | 'warn' | 'good' = 'info'): void {
  noticeText.value = message;
  noticeTone.value = tone;
}

function applyAttributes(next: Coc7Attributes): void {
  attributes.str = next.str;
  attributes.con = next.con;
  attributes.siz = next.siz;
  attributes.dex = next.dex;
  attributes.app = next.app;
  attributes.int = next.int;
  attributes.pow = next.pow;
  attributes.edu = next.edu;
}

function applyDraftToEditor(draft: CharacterSheetDraftV1): void {
  name.value = draft.profile.name;
  age.value = draft.profile.age;
  background.value = draft.profile.background;
  creationMethod.value = draft.creationMethod;
  applyAttributes(draft.attributes);
  luck.value = draft.luck;

  const occ = COC7_OCCUPATION_MAP[draft.occupationId] ?? COC7_OCCUPATION_MAP.custom;
  occupationId.value = occ.id;
  occupationFormulaId.value = occ.formulas.some((f) => f.id === draft.occupationFormulaId)
    ? draft.occupationFormulaId
    : occ.formulas[0].id;
  occupationChoices.value = draft.occupationChoices.length > 0
    ? [...draft.occupationChoices]
    : buildDefaultOccupationChoices(occ);

  for (const def of COC7_SKILL_DEFINITIONS) {
    allocationMap[def.id] = { occupationPoints: 0, interestPoints: 0 };
  }
  for (const item of draft.allocations) {
    if (allocationMap[item.skillId]) {
      allocationMap[item.skillId] = {
        occupationPoints: item.occupationPoints,
        interestPoints: item.interestPoints,
      };
    }
  }

  // Never trust imported tickets.
  coc5Ticket.value = null;
  selectedCandidateIndex.value = null;
  luckTicket.value = null;
  validatedSheet.value = null;
  serverErrors.value = [];
}

if (props.initialDraft) {
  applyDraftToEditor(props.initialDraft);
}

function choicesMatchOccupation(occ: typeof defaultOccupation, choices: readonly string[]): boolean {
  const expected = occ.choiceGroups.reduce((sum, group) => sum + group.choose, 0) + occ.freeSkills;
  if (choices.length !== expected) {
    return false;
  }

  const fixedSet = new Set(occ.fixedSkills);
  let cursor = 0;
  for (const group of occ.choiceGroups) {
    const allowed = new Set(group.skills);
    for (let slot = 0; slot < group.choose; slot++) {
      const id = choices[cursor++];
      if (!allowed.has(id) || fixedSet.has(id)) {
        return false;
      }
    }
  }

  const freeAllowed = new Set(COC7_FREE_CHOICE_SKILL_IDS);
  for (let slot = 0; slot < occ.freeSkills; slot++) {
    const id = choices[cursor++];
    if (!freeAllowed.has(id) || fixedSet.has(id)) {
      return false;
    }
  }

  return true;
}

function clearNonOccupationPoints(): void {
  const occSet = occupationSkillSet.value;
  for (const def of COC7_SKILL_DEFINITIONS) {
    if (!occSet.has(def.id) && allocationMap[def.id].occupationPoints !== 0) {
      allocationMap[def.id].occupationPoints = 0;
    }
  }
}

watch(occupationId, (nextId) => {
  const occ = COC7_OCCUPATION_MAP[nextId] ?? COC7_OCCUPATION_MAP.custom;
  if (!occ.formulas.some((f) => f.id === occupationFormulaId.value)) {
    occupationFormulaId.value = occ.formulas[0].id;
  }
  if (!choicesMatchOccupation(occ, occupationChoices.value)) {
    occupationChoices.value = buildDefaultOccupationChoices(occ, []);
  }
  clearNonOccupationPoints();
});

watch(occupationChoices, () => {
  clearNonOccupationPoints();
});

watch(creationMethod, (nextMethod) => {
  validatedSheet.value = null;
  serverErrors.value = [];
  if (nextMethod === 'pointbuy480') {
    selectedCandidateIndex.value = null;
  }
});

function updateChoice(index: number, nextSkillId: string): void {
  const updated = [...occupationChoices.value];
  updated[index] = nextSkillId;
  occupationChoices.value = updated;
}

function updateAttribute(key: Coc7AttributeKey, rawValue: string): void {
  if (attributesLockedByServerRoll.value) {
    return;
  }
  const parsed = Number(rawValue);
  attributes[key] = Number.isFinite(parsed) ? Math.trunc(parsed) : 0;
}

function updateLuck(rawValue: string): void {
  if (luckLockedByServerRoll.value) {
    return;
  }
  const parsed = Number(rawValue);
  luck.value = Number.isFinite(parsed) ? Math.trunc(parsed) : 0;
}

function updateSkillPoints(skillId: string, kind: 'occupationPoints' | 'interestPoints', rawValue: string): void {
  const parsed = Number(rawValue);
  const clean = Number.isFinite(parsed) ? Math.max(0, Math.trunc(parsed)) : 0;
  allocationMap[skillId][kind] = clean;
}

function fillPointBuySample(): void {
  creationMethod.value = 'pointbuy480';
  coc5Ticket.value = null;
  selectedCandidateIndex.value = null;
  applyAttributes(COC7_POINT_BUY_SAMPLE);
  setNotice('已填入合计 480 的示例属性（不含幸运）。', 'good');
}

async function requestServerCoc5Roll(): Promise<void> {
  if (busyAction.value !== 'none') return;
  busyAction.value = 'roll_coc5';
  serverErrors.value = [];
  try {
    const ticket = await props.adapter.rollCoc5();
    coc5Ticket.value = ticket;
    selectedCandidateIndex.value = null;
    creationMethod.value = 'coc5';
    setNotice('服务端已生成 5 组属性候选，请点选其中 1 组。', 'good');
  } catch {
    setNotice('向服务端请求 5 组属性失败，请稍后重试。', 'warn');
  } finally {
    busyAction.value = 'none';
  }
}

function selectCoc5Candidate(candidate: Coc5CandidateSet): void {
  creationMethod.value = 'coc5';
  selectedCandidateIndex.value = candidate.index;
  applyAttributes(candidate.attributes);
  if (!luckTicket.value) {
    luck.value = candidate.luck;
  }
  setNotice(`已选择服务端第 ${candidate.index + 1} 组属性（八项合计 ${candidate.attributeTotal}）。`, 'good');
}

async function requestServerLuckRoll(): Promise<void> {
  if (busyAction.value !== 'none') return;
  busyAction.value = 'roll_luck';
  serverErrors.value = [];
  try {
    const ticket = await props.adapter.rollLuck();
    luckTicket.value = ticket;
    luck.value = ticket.luck;
    setNotice(`服务端已单独掷出幸运：${ticket.luck}。`, 'good');
  } catch {
    setNotice('向服务端请求幸运掷骰失败，请稍后重试。', 'warn');
  } finally {
    busyAction.value = 'none';
  }
}

function clearIndependentLuckTicket(): void {
  luckTicket.value = null;
  if (creationMethod.value === 'coc5' && coc5Ticket.value && selectedCandidateIndex.value !== null) {
    const candidate = coc5Ticket.value.candidates.find((c) => c.index === selectedCandidateIndex.value);
    if (candidate) {
      luck.value = candidate.luck;
    }
  }
  setNotice('已取消独立幸运票据。', 'info');
}

function resetSkillColumn(kind: 'occupationPoints' | 'interestPoints'): void {
  for (const def of COC7_SKILL_DEFINITIONS) {
    if (!def.locked) {
      allocationMap[def.id][kind] = 0;
    }
  }
}

function applyAutoAllocateExample(): void {
  const auto = buildAutoAllocatedSkillMap(
    attributes,
    currentOccupation.value,
    occupationFormulaId.value,
    occupationChoices.value,
    activeHouseRules.value,
  );
  for (const def of COC7_SKILL_DEFINITIONS) {
    allocationMap[def.id] = { ...auto.allocations[def.id] };
  }
  if (auto.unallocatedOccupation > 0 || auto.unallocatedInterest > 0) {
    setNotice('可分配空间不足，请手动调整职业技能选择后再分配。', 'warn');
  } else {
    setNotice('已生成可编辑的技能分配示例（最终以服务端校验为准）。', 'good');
  }
}

function buildDraftPayload(): CharacterSheetDraftV1 {
  const allocations: SkillAllocationDraft[] = COC7_SKILL_DEFINITIONS
    .map((def) => ({
      skillId: def.id,
      occupationPoints: Math.trunc(Number(allocationMap[def.id]?.occupationPoints || 0)),
      interestPoints: Math.trunc(Number(allocationMap[def.id]?.interestPoints || 0)),
    }))
    .filter((entry) => entry.occupationPoints !== 0 || entry.interestPoints !== 0);

  const payload: CharacterSheetDraftV1 = {
    schemaVersion: CHARACTER_SHEET_SCHEMA_VERSION,
    system: CHARACTER_SHEET_SYSTEM,
    profile: {
      name: name.value.trim(),
      age: Math.trunc(Number(age.value || 0)),
      background: background.value,
    },
    creationMethod: creationMethod.value,
    attributes: {
      str: Math.trunc(Number(attributes.str || 0)),
      con: Math.trunc(Number(attributes.con || 0)),
      siz: Math.trunc(Number(attributes.siz || 0)),
      dex: Math.trunc(Number(attributes.dex || 0)),
      app: Math.trunc(Number(attributes.app || 0)),
      int: Math.trunc(Number(attributes.int || 0)),
      pow: Math.trunc(Number(attributes.pow || 0)),
      edu: Math.trunc(Number(attributes.edu || 0)),
    },
    luck: Math.trunc(Number(luck.value || 0)),
    occupationId: occupationId.value,
    occupationFormulaId: occupationFormulaId.value,
    occupationChoices: [...occupationChoices.value],
    allocations,
  };

  if (creationMethod.value === 'coc5' && coc5Ticket.value && selectedCandidateIndex.value !== null) {
    payload.coc5Selection = {
      ticketId: coc5Ticket.value.ticketId,
      candidateIndex: selectedCandidateIndex.value,
      ...(luckTicket.value ? { luckTicketId: luckTicket.value.ticketId } : {}),
    };
  } else if (luckTicket.value) {
    payload.luckTicketId = luckTicket.value.ticketId;
  }

  return payload;
}

function handleExportDraft(): void {
  const json = exportCharacterDraftJson(buildDraftPayload());
  exportedJsonOutput.value = json;
  emit('exported', json);
  setNotice('已生成可移植的 CharacterSheetV1 草案 JSON（不含服务端票据、衍生值或身份标识）。', 'good');
}

function handleImportDraft(): void {
  importError.value = '';
  importWarnings.value = [];
  const result = importCharacterDraftJson(importJsonInput.value);
  if (!result.ok) {
    importError.value = result.error;
    return;
  }

  applyDraftToEditor(result.draft);
  importWarnings.value = result.warnings;
  setNotice(
    result.importedFromLegacySp
      ? '已转换并载入旧版单人 CoC7 角色卡草案，请核对后提交服务端校验。'
      : '已载入 CharacterSheetV1 角色卡草案，请核对后提交服务端校验。',
    result.warnings.length > 0 ? 'warn' : 'good',
  );
}

async function handleSubmit(): Promise<void> {
  if (busyAction.value !== 'none') return;
  busyAction.value = 'submit';
  serverErrors.value = [];
  validatedSheet.value = null;

  try {
    const payload = buildDraftPayload();
    const result = await props.adapter.submitDraft(payload);
    if (result.ok) {
      validatedSheet.value = result.sheet;
      setNotice('服务端校验通过，已生成权威不可变角色卡。', 'good');
      emit('validated', result.sheet);
    } else {
      serverErrors.value = result.errors;
      setNotice(`服务端校验未通过（${result.errors.length} 项问题），请根据提示修正。`, 'warn');
    }
  } catch {
    serverErrors.value = [{ code: 'submission_failed', message: '提交服务端校验失败，请检查网络连接后重试。' }];
    setNotice('提交服务端校验失败。', 'warn');
  } finally {
    busyAction.value = 'none';
  }
}

function skillDisplayName(id: string): string {
  return COC7_SKILL_MAP[id]?.name ?? id;
}
</script>

<template>
  <section class="coc7-editor" aria-label="CoC 7 角色卡编辑器">
    <header class="editor-header">
      <div>
        <p class="editor-kicker">COC 7TH EDITION · 服务端权威校验</p>
        <h2>调查员角色档案</h2>
        <p class="editor-subtitle">
          客户端仅负责草稿编辑与本地预览；掷骰结果、衍生属性与技能点合法性全部以服务端权威校验为准。
        </p>
      </div>
      <div class="rule-pill">
        房规上限：职业 {{ activeHouseRules.occupationSkillCap }} / 非职业 {{ activeHouseRules.nonOccupationSkillCap }}
      </div>
    </header>

    <form class="editor-form" @submit.prevent="handleSubmit">
      <!-- 1. 档案与创角方式 -->
      <section class="editor-card">
        <h3>基础档案与职业模板</h3>
        <div class="grid-four">
          <div class="field">
            <label for="coc7-name">姓名</label>
            <input
              id="coc7-name"
              v-model="name"
              data-testid="input-name"
              type="text"
              :maxlength="COC7_MAX_NAME_LENGTH"
              placeholder="例如：沈默"
            />
          </div>
          <div class="field">
            <label for="coc7-age">年龄</label>
            <input
              id="coc7-age"
              v-model.number="age"
              data-testid="input-age"
              type="number"
              :min="COC7_AGE_MIN"
              :max="COC7_AGE_MAX"
            />
          </div>
          <div class="field">
            <label for="coc7-method">创角方式</label>
            <select id="coc7-method" v-model="creationMethod" data-testid="select-method">
              <option value="coc5">天命五选一（.coc5）</option>
              <option value="pointbuy480">480 购点（不含幸运）</option>
            </select>
          </div>
          <div class="field">
            <label for="coc7-occupation">职业模板</label>
            <select id="coc7-occupation" v-model="occupationId" data-testid="select-occupation">
              <option v-for="occ in COC7_OCCUPATIONS" :key="occ.id" :value="occ.id">
                {{ occ.name }}
              </option>
            </select>
          </div>
        </div>
      </section>

      <!-- 2. 服务端掷骰 / 购点工具条 -->
      <section class="editor-card">
        <h3>属性生成（服务端掷骰 / 480 购点）</h3>
        <div class="action-row">
          <button
            type="button"
            class="btn-secondary"
            data-testid="btn-roll-coc5"
            :disabled="busyAction !== 'none'"
            @click="requestServerCoc5Roll"
          >
            {{ busyAction === 'roll_coc5' ? '服务端掷骰中…' : '向服务端生成 5 组属性' }}
          </button>
          <button
            type="button"
            class="btn-secondary"
            data-testid="btn-roll-luck"
            :disabled="busyAction !== 'none'"
            @click="requestServerLuckRoll"
          >
            {{ busyAction === 'roll_luck' ? '掷骰中…' : '向服务端单独掷幸运' }}
          </button>
          <button
            type="button"
            class="btn-secondary"
            data-testid="btn-fill-480"
            :disabled="busyAction !== 'none'"
            @click="fillPointBuySample"
          >
            填入 480 示例
          </button>
          <button
            v-if="luckTicket"
            type="button"
            class="btn-quiet"
            data-testid="btn-clear-luck-ticket"
            @click="clearIndependentLuckTicket"
          >
            取消独立幸运票据
          </button>
        </div>

        <p class="muted-note">
          480 购点仅计算八项基础属性且每项须为 5 的倍数，幸运另算；天命五选一须选中服务端签发的一组候选属性，且禁止客户端手改。
        </p>

        <div v-if="coc5Ticket" class="candidate-grid" data-testid="coc5-candidates">
          <button
            v-for="candidate in coc5Ticket.candidates"
            :key="candidate.index"
            type="button"
            class="candidate-card"
            :class="{ selected: selectedCandidateIndex === candidate.index }"
            :data-testid="`coc5-candidate-${candidate.index}`"
            @click="selectCoc5Candidate(candidate)"
          >
            <strong>第 {{ candidate.index + 1 }} 组</strong>
            <span class="candidate-attrs">
              STR {{ candidate.attributes.str }} · CON {{ candidate.attributes.con }} · SIZ {{ candidate.attributes.siz }} · DEX {{ candidate.attributes.dex }}
              / APP {{ candidate.attributes.app }} · INT {{ candidate.attributes.int }} · POW {{ candidate.attributes.pow }} · EDU {{ candidate.attributes.edu }}
            </span>
            <span class="candidate-meta">
              LUCK {{ candidate.luck }} · 八项合计 {{ candidate.attributeTotal }}
            </span>
          </button>
        </div>
      </section>

      <!-- 3. 八项基础属性与衍生预览 -->
      <section class="editor-card">
        <h3>八项基础属性与衍生预览</h3>
        <div class="grid-four">
          <div v-for="attrDef in COC7_ATTRIBUTE_DEFINITIONS" :key="attrDef.key" class="field">
            <label :for="`coc7-attr-${attrDef.key}`">
              {{ attrDef.label }}
              <small>（{{ attrDef.min }}～{{ attrDef.max }}）</small>
            </label>
            <input
              :id="`coc7-attr-${attrDef.key}`"
              :data-testid="`attr-${attrDef.key}`"
              type="number"
              :min="attrDef.min"
              :max="attrDef.max"
              :step="COC7_POINT_BUY_STEP"
              :readonly="attributesLockedByServerRoll"
              :value="attributes[attrDef.key]"
              @input="updateAttribute(attrDef.key, ($event.target as HTMLInputElement).value)"
            />
          </div>
        </div>

        <div class="grid-four derived-grid">
          <div class="field">
            <label>八项合计</label>
            <input data-testid="preview-attr-total" readonly :value="attributeTotal" />
          </div>
          <div class="field">
            <label for="coc7-luck">
              幸运 LUCK（不计入 480）
              <small v-if="luckTicket">· 服务端票据锁定</small>
            </label>
            <input
              id="coc7-luck"
              data-testid="input-luck"
              type="number"
              :min="COC7_LUCK_MIN"
              :max="COC7_LUCK_MAX"
              :step="COC7_LUCK_STEP"
              :readonly="luckLockedByServerRoll"
              :value="luck"
              @input="updateLuck(($event.target as HTMLInputElement).value)"
            />
          </div>
          <div class="field">
            <label>初始 / 最大 HP（预览）</label>
            <input data-testid="preview-max-hp" readonly :value="derivedPreview.maxHp" />
          </div>
          <div class="field">
            <label>初始 SAN = POW（预览 / 上限 99）</label>
            <input data-testid="preview-initial-san" readonly :value="derivedPreview.initialSan" />
          </div>
        </div>

        <div
          class="status-banner"
          :class="{ warn: creationMethod === 'pointbuy480' && attributeTotal !== COC7_POINT_BUY_TOTAL }"
          data-testid="pointbuy-status"
        >
          <template v-if="creationMethod === 'pointbuy480'">
            当前八项合计：{{ attributeTotal }} / {{ COC7_POINT_BUY_TOTAL }}，差值
            {{ pointBuyDelta >= 0 ? `+${pointBuyDelta}` : pointBuyDelta }}（不含幸运）。
          </template>
          <template v-else>
            当前八项合计：{{ attributeTotal }}；天命模式不限制合计，提交时须绑定已选服务端候选组。
          </template>
          <span class="derived-hint">初始 HP / SAN 仅作创角预览，不代表运行期当前生命或理智。</span>
        </div>
      </section>

      <!-- 4. 职业公式与职业技能选择 -->
      <section class="editor-card">
        <h3>职业公式与职业技能</h3>
        <div class="grid-three">
          <div class="field">
            <label for="coc7-formula">职业点计算公式</label>
            <select id="coc7-formula" v-model="occupationFormulaId" data-testid="select-formula">
              <option v-for="formula in currentOccupation.formulas" :key="formula.id" :value="formula.id">
                {{ formula.label }}
              </option>
            </select>
          </div>
          <div class="field">
            <label>信用评级要求范围</label>
            <input
              data-testid="credit-range"
              readonly
              :value="`${currentOccupation.credit[0]}～${currentOccupation.credit[1]}`"
            />
          </div>
          <div class="field">
            <label>固定职业技能</label>
            <div class="fixed-skills-box">
              {{ currentOccupation.fixedSkills.length ? currentOccupation.fixedSkills.map(skillDisplayName).join('、') : '无' }}
              （信用评级自动列为职业技能）
            </div>
          </div>
        </div>

        <div v-if="choiceSlots.length > 0" class="grid-three choice-grid">
          <div v-for="slot in choiceSlots" :key="slot.index" class="field">
            <label :for="`coc7-choice-${slot.index}`">{{ slot.label }}</label>
            <select
              :id="`coc7-choice-${slot.index}`"
              :data-testid="`occ-choice-${slot.index}`"
              :value="occupationChoices[slot.index] ?? ''"
              @change="updateChoice(slot.index, ($event.target as HTMLSelectElement).value)"
            >
              <option v-for="skillId in slot.options" :key="skillId" :value="skillId">
                {{ skillDisplayName(skillId) }}
              </option>
            </select>
          </div>
        </div>

        <p v-if="hasDuplicateOccupationChoices" class="error-inline" role="alert">
          职业自选技能存在重复或与固定职业技能冲突，请调整后再提交。
        </p>
      </section>

      <!-- 5. 技能分配表 -->
      <section class="editor-card">
        <h3>技能点分配</h3>
        <div class="skill-toolbar">
          <div class="field grow">
            <label for="coc7-skill-filter">筛选技能</label>
            <input
              id="coc7-skill-filter"
              v-model="skillFilter"
              data-testid="skill-filter"
              type="text"
              placeholder="输入中文技能名或英文 ID"
            />
          </div>
          <div class="field">
            <label for="coc7-skill-category">分类</label>
            <select id="coc7-skill-category" v-model="skillCategory" data-testid="skill-category">
              <option value="all">全部分类</option>
              <option v-for="cat in COC7_SKILL_CATEGORIES" :key="cat" :value="cat">
                {{ cat }}
              </option>
            </select>
          </div>
          <div class="toolbar-buttons">
            <button type="button" class="btn-secondary" data-testid="btn-auto-allocate" @click="applyAutoAllocateExample">
              智能分配示例
            </button>
            <button type="button" class="btn-quiet" data-testid="btn-reset-occ" @click="resetSkillColumn('occupationPoints')">
              清空职业点
            </button>
            <button type="button" class="btn-quiet" data-testid="btn-reset-int" @click="resetSkillColumn('interestPoints')">
              清空兴趣点
            </button>
          </div>
        </div>

        <p class="muted-note">
          职业技能点按职业公式计算；个人兴趣点 = INT × 2。默认上限：职业 {{ activeHouseRules.occupationSkillCap }} / 非职业 {{ activeHouseRules.nonOccupationSkillCap }}（基础值天然高于上限时保留基础值，但不可继续加点）。克苏鲁神话锁定。
        </p>

        <div class="budget-bar" data-testid="budget-status">
          <div class="budget-item">
            <span>职业技能点</span>
            <strong :class="occupationRemaining === 0 ? 'good' : 'bad'" data-testid="occ-budget">
              {{ occupationPointsSpent }} / {{ occupationPointsTotal }}（剩余 {{ occupationRemaining }}）
            </strong>
          </div>
          <div class="budget-item">
            <span>个人兴趣点</span>
            <strong :class="interestRemaining === 0 ? 'good' : 'bad'" data-testid="int-budget">
              {{ interestPointsSpent }} / {{ interestPointsTotal }}（剩余 {{ interestRemaining }}）
            </strong>
          </div>
          <div class="budget-item">
            <span>信用评级 / 校验状态</span>
            <strong :class="creditValid && invalidRowCount === 0 ? 'good' : 'bad'" data-testid="credit-status">
              {{ creditRatingValue }}（要求 {{ currentOccupation.credit[0] }}～{{ currentOccupation.credit[1] }}）
              <template v-if="invalidRowCount > 0">· {{ invalidRowCount }} 项越界</template>
            </strong>
          </div>
        </div>

        <div class="skill-table-wrap">
          <table class="skill-table">
            <thead>
              <tr>
                <th>技能</th>
                <th>基础值</th>
                <th>职业</th>
                <th>职业点</th>
                <th>兴趣点</th>
                <th>最终值</th>
                <th>困难 / 极难</th>
                <th>上限</th>
              </tr>
            </thead>
            <tbody>
              <tr
                v-for="row in visibleSkillRows"
                :key="row.id"
                :data-testid="`skill-row-${row.id}`"
                :class="{ 'occupation-row': row.isOccupation, 'invalid-row': row.invalid }"
              >
                <td class="skill-name-cell">
                  <strong>{{ row.name }}</strong>
                  <small>{{ row.category }}<template v-if="row.locked"> · 已锁定</template></small>
                </td>
                <td :data-testid="`skill-base-${row.id}`">{{ row.base }}</td>
                <td>{{ row.isOccupation ? '★ 是' : '否' }}</td>
                <td>
                  <input
                    :data-testid="`skill-occ-${row.id}`"
                    type="number"
                    min="0"
                    max="99"
                    step="1"
                    :disabled="!row.isOccupation || row.locked"
                    :value="row.occupationPoints"
                    @input="updateSkillPoints(row.id, 'occupationPoints', ($event.target as HTMLInputElement).value)"
                  />
                </td>
                <td>
                  <input
                    :data-testid="`skill-int-${row.id}`"
                    type="number"
                    min="0"
                    max="99"
                    step="1"
                    :disabled="row.locked"
                    :value="row.interestPoints"
                    @input="updateSkillPoints(row.id, 'interestPoints', ($event.target as HTMLInputElement).value)"
                  />
                </td>
                <td :data-testid="`skill-final-${row.id}`" class="final-cell">{{ row.finalValue }}</td>
                <td>{{ row.hardTarget }} / {{ row.extremeTarget }}</td>
                <td :data-testid="`skill-cap-${row.id}`">{{ row.cap }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </section>

      <!-- 6. 背景描述 -->
      <section class="editor-card">
        <h3>人物背景</h3>
        <div class="field">
          <label for="coc7-background">
            背景描述
            <small>（{{ background.length }} / {{ COC7_MAX_BACKGROUND_LENGTH }}）</small>
          </label>
          <textarea
            id="coc7-background"
            v-model="background"
            data-testid="input-background"
            rows="4"
            :maxlength="COC7_MAX_BACKGROUND_LENGTH"
            placeholder="记录调查员经历、特质与动机（纯文本，不支持 HTML）。"
          />
        </div>
      </section>

      <!-- 7. 导入与导出 -->
      <section class="editor-card">
        <h3>版本化草案 JSON 导入 / 导出</h3>
        <div class="grid-two">
          <div class="field">
            <label for="coc7-import-json">导入 JSON（支持 CharacterSheetV1 或旧版单人 CoC7 转换）</label>
            <textarea
              id="coc7-import-json"
              v-model="importJsonInput"
              data-testid="textarea-import-json"
              rows="5"
              placeholder="粘贴角色卡草案 JSON 或旧版单人 CoC7 JSON"
            />
            <div class="action-row compact">
              <button type="button" class="btn-secondary" data-testid="btn-import-json" @click="handleImportDraft">
                安全解析并载入草案
              </button>
            </div>
            <p v-if="importError" class="error-inline" data-testid="import-error" role="alert">
              {{ importError }}
            </p>
            <ul v-if="importWarnings.length > 0" class="warning-list" data-testid="import-warnings">
              <li v-for="(warning, idx) in importWarnings" :key="idx">{{ warning }}</li>
            </ul>
          </div>

          <div class="field">
            <label for="coc7-export-json">导出 CharacterSheetV1 草案 JSON</label>
            <textarea
              id="coc7-export-json"
              readonly
              data-testid="textarea-export-json"
              rows="5"
              :value="exportedJsonOutput"
              placeholder="点击下方按钮生成不含衍生值、票据与身份标识的可移植草案 JSON"
            />
            <div class="action-row compact">
              <button type="button" class="btn-secondary" data-testid="btn-export-json" @click="handleExportDraft">
                导出当前草案 JSON
              </button>
            </div>
          </div>
        </div>
      </section>

      <!-- 8. 提交与服务端权威反馈 -->
      <section class="editor-card submit-card">
        <div class="action-row">
          <button
            type="submit"
            class="btn-primary"
            data-testid="btn-submit-character"
            :disabled="busyAction !== 'none'"
          >
            {{ busyAction === 'submit' ? '服务端校验中…' : '提交服务端校验并生成角色卡' }}
          </button>
        </div>

        <p v-if="noticeText" class="status-banner" :class="noticeTone" data-testid="editor-notice">
          {{ noticeText }}
        </p>

        <div v-if="serverErrors.length > 0" class="error-panel" data-testid="server-errors" role="alert">
          <strong>服务端校验未通过：</strong>
          <ul>
            <li v-for="(err, idx) in serverErrors" :key="`${err.code}-${idx}`">
              {{ err.message }}<span v-if="err.field">（{{ err.field }}）</span>
            </li>
          </ul>
        </div>

        <div v-if="validatedSheet" class="validated-summary" data-testid="validated-summary">
          <strong>服务端权威校验通过：{{ validatedSheet.profile.name }}</strong>
          <p>
            职业：{{ validatedSheet.occupationName }}（{{ validatedSheet.occupationFormulaLabel }}） ·
            初始 HP {{ validatedSheet.derived.initialHp }} / 初始 SAN {{ validatedSheet.derived.initialSan }} ·
            幸运 {{ validatedSheet.luck }} · 八项合计 {{ validatedSheet.attributeTotal }}
          </p>
          <p v-if="validatedSheet.profile.background" class="validated-bg" data-testid="validated-background">
            {{ validatedSheet.profile.background }}
          </p>
        </div>
      </section>
    </form>
  </section>
</template>

<style scoped>
.coc7-editor {
  max-width: 1120px;
  margin: 0 auto;
  color: var(--ink, #202b2d);
  display: grid;
  gap: 18px;
}

.editor-header {
  display: flex;
  flex-wrap: wrap;
  justify-content: space-between;
  align-items: flex-end;
  gap: 12px;
  border-bottom: 1px solid var(--line, #d6d5c9);
  padding-bottom: 16px;
}

.editor-kicker {
  margin: 0 0 6px;
  color: var(--blue, #1f6f78);
  font: 700 12px/1.2 "SFMono-Regular", Consolas, monospace;
  letter-spacing: 0.12em;
}

.editor-subtitle {
  margin: 4px 0 0;
  color: var(--muted, #647174);
  font-size: 14px;
}

.rule-pill {
  padding: 6px 12px;
  border-radius: 999px;
  border: 1px solid var(--line, #d6d5c9);
  background: #edf5f1;
  color: var(--blue-dark, #16545b);
  font-size: 12px;
  font-weight: 700;
}

.editor-form {
  display: grid;
  gap: 16px;
}

.editor-card {
  border: 1px solid var(--line, #d6d5c9);
  border-radius: 12px;
  background: var(--paper, #fffdf8);
  padding: 18px 20px;
}

.editor-card h3 {
  margin: 0 0 12px;
  font-size: 17px;
}

.grid-two {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 14px;
}

.grid-three {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 12px;
}

.grid-four {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 12px;
}

.derived-grid {
  margin-top: 12px;
}

.choice-grid {
  margin-top: 12px;
}

.field {
  display: flex;
  flex-direction: column;
  gap: 5px;
}

.field.grow {
  flex: 1;
}

.field label {
  margin: 0;
  font-size: 13px;
  font-weight: 700;
  color: var(--muted, #647174);
}

.field input,
.field select,
.field textarea {
  width: 100%;
  border: 1px solid var(--line, #d6d5c9);
  border-radius: 8px;
  padding: 9px 11px;
  font: inherit;
  color: var(--ink, #202b2d);
  background: #fffefa;
}

.field input[readonly] {
  background: #f2f1ea;
  color: #465356;
}

.fixed-skills-box {
  border: 1px dashed var(--line, #d6d5c9);
  border-radius: 8px;
  padding: 9px 11px;
  font-size: 13px;
  background: #faf8f2;
}

.action-row {
  display: flex;
  flex-wrap: wrap;
  gap: 10px;
  align-items: center;
}

.action-row.compact {
  margin-top: 8px;
}

.btn-primary,
.btn-secondary,
.btn-quiet {
  min-height: 38px;
  border-radius: 8px;
  padding: 0 14px;
  font-weight: 700;
  border: 1px solid transparent;
  cursor: pointer;
}

.btn-primary {
  background: var(--blue, #1f6f78);
  color: #fff;
}

.btn-secondary {
  background: #e8f0ed;
  color: var(--blue-dark, #16545b);
}

.btn-quiet {
  background: transparent;
  border-color: var(--line, #d6d5c9);
  color: var(--muted, #647174);
}

.muted-note {
  margin: 10px 0 0;
  color: var(--muted, #647174);
  font-size: 13px;
}

.candidate-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(220px, 1fr));
  gap: 10px;
  margin-top: 12px;
}

.candidate-card {
  text-align: left;
  border: 1px solid var(--line, #d6d5c9);
  border-radius: 10px;
  padding: 10px 12px;
  background: #fffefa;
  display: grid;
  gap: 4px;
  cursor: pointer;
}

.candidate-card.selected {
  border-color: var(--blue, #1f6f78);
  background: #e9f3f0;
}

.candidate-attrs,
.candidate-meta {
  font-size: 12px;
  color: var(--muted, #647174);
}

.status-banner {
  margin: 12px 0 0;
  padding: 10px 12px;
  border-radius: 8px;
  border-left: 4px solid var(--blue, #1f6f78);
  background: #edf5f1;
  font-size: 13px;
}

.status-banner.warn {
  border-left-color: var(--orange, #ef8952);
  background: #fdf3ea;
}

.status-banner.good {
  border-left-color: var(--green, #2d855e);
  background: #e7f2ea;
}

.derived-hint {
  display: block;
  margin-top: 4px;
  color: var(--muted, #647174);
  font-size: 12px;
}

.skill-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: 12px;
  align-items: flex-end;
}

.toolbar-buttons {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}

.budget-bar {
  margin: 12px 0;
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 10px;
}

.budget-item {
  border: 1px solid var(--line, #d6d5c9);
  border-radius: 8px;
  padding: 9px 12px;
  background: #faf8f2;
  display: flex;
  flex-direction: column;
  gap: 2px;
  font-size: 13px;
}

.budget-item .good {
  color: var(--green, #2d855e);
}

.budget-item .bad {
  color: var(--red, #a33f3f);
}

.skill-table-wrap {
  max-height: 440px;
  overflow: auto;
  border: 1px solid var(--line, #d6d5c9);
  border-radius: 8px;
}

.skill-table {
  width: 100%;
  border-collapse: collapse;
  font-size: 13px;
}

.skill-table th,
.skill-table td {
  padding: 7px 9px;
  border-bottom: 1px solid #eceae1;
  text-align: left;
}

.skill-table thead th {
  position: sticky;
  top: 0;
  background: #f5f1e8;
  z-index: 1;
}

.skill-table input {
  width: 68px;
  padding: 5px 7px;
  border: 1px solid var(--line, #d6d5c9);
  border-radius: 6px;
}

.skill-name-cell {
  display: flex;
  flex-direction: column;
}

.skill-name-cell small {
  color: var(--muted, #647174);
  font-size: 11px;
}

.occupation-row {
  background: #f2f8f5;
}

.invalid-row {
  background: #fbeae7;
}

.final-cell {
  font-weight: 700;
}

.error-inline,
.error-panel {
  margin-top: 10px;
  padding: 10px 12px;
  border-left: 4px solid var(--red, #a33f3f);
  background: #f9e8e3;
  color: #7d3030;
  border-radius: 6px;
  font-size: 13px;
}

.warning-list {
  margin: 8px 0 0;
  padding-left: 18px;
  color: #8c521b;
  font-size: 13px;
}

.validated-summary {
  margin-top: 12px;
  padding: 12px 14px;
  border-left: 4px solid var(--green, #2d855e);
  background: #e7f2ea;
  border-radius: 6px;
  font-size: 13px;
}

@media (max-width: 820px) {
  .grid-two,
  .grid-three,
  .grid-four,
  .budget-bar {
    grid-template-columns: 1fr;
  }
}
</style>

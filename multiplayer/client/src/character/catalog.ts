import type {
  Coc7AttributeDefinition,
  Coc7AttributeKey,
  Coc7Attributes,
  Coc7HouseRules,
  Coc7InitialDerivedStats,
  Coc7OccupationDefinition,
  Coc7SkillDefinition,
} from './contracts';

export const COC7_POINT_BUY_TOTAL = 480;
export const COC7_POINT_BUY_STEP = 5;
export const COC7_LUCK_MIN = 15;
export const COC7_LUCK_MAX = 90;
export const COC7_LUCK_STEP = 5;
export const COC7_AGE_MIN = 15;
export const COC7_AGE_MAX = 99;
export const COC7_MAX_NAME_LENGTH = 80;
export const COC7_MAX_BACKGROUND_LENGTH = 2000;
export const COC7_MAX_SAN = 99;
export const COC7_CREDIT_RATING_ID = 'credit_rating';
export const COC7_CTHULHU_MYTHOS_ID = 'cthulhu_mythos';
export const COC7_SPOT_HIDDEN_ID = 'spot_hidden';
export const COC7_RUNTIME_SPOT_HIDDEN_KEY = 'spotHidden';

export const COC7_DEFAULT_HOUSE_RULES: Coc7HouseRules = Object.freeze({
  occupationSkillCap: 80,
  nonOccupationSkillCap: 60,
});

export const COC7_POINT_BUY_SAMPLE: Coc7Attributes = Object.freeze({
  str: 50,
  con: 50,
  siz: 60,
  dex: 50,
  app: 50,
  int: 70,
  pow: 70,
  edu: 80,
});

export const COC7_ATTRIBUTE_DEFINITIONS: readonly Coc7AttributeDefinition[] = Object.freeze([
  { key: 'str', label: '力量 STR', min: 15, max: 90 },
  { key: 'con', label: '体质 CON', min: 15, max: 90 },
  { key: 'siz', label: '体型 SIZ', min: 40, max: 90 },
  { key: 'dex', label: '敏捷 DEX', min: 15, max: 90 },
  { key: 'app', label: '外貌 APP', min: 15, max: 90 },
  { key: 'int', label: '智力 INT', min: 40, max: 90 },
  { key: 'pow', label: '意志 POW', min: 15, max: 90 },
  { key: 'edu', label: '教育 EDU', min: 40, max: 90 },
]);

export const COC7_ATTRIBUTE_KEYS: readonly Coc7AttributeKey[] = Object.freeze(
  COC7_ATTRIBUTE_DEFINITIONS.map((item) => item.key),
);

export const COC7_ATTRIBUTE_LABELS: Readonly<Record<Coc7AttributeKey, string>> = Object.freeze({
  str: '力量 STR',
  con: '体质 CON',
  siz: '体型 SIZ',
  dex: '敏捷 DEX',
  app: '外貌 APP',
  int: '智力 INT',
  pow: '意志 POW',
  edu: '教育 EDU',
});

/**
 * Faithful typed port of frozen Single Player COC_SKILL_DEFINITIONS (src/scenarios/library.js).
 */
export const COC7_SKILL_DEFINITIONS: readonly Coc7SkillDefinition[] = Object.freeze([
  { id: 'accounting', name: '会计', base: 5, category: '知识' },
  { id: 'anthropology', name: '人类学', base: 1, category: '知识' },
  { id: 'appraise', name: '估价', base: 5, category: '调查' },
  { id: 'archaeology', name: '考古学', base: 1, category: '知识' },
  { id: 'art_any', name: '艺术/手艺（自选）', base: 5, category: '技艺' },
  { id: 'art_literature', name: '艺术/手艺（文学）', base: 5, category: '技艺' },
  { id: 'art_photography', name: '艺术/手艺（摄影）', base: 5, category: '技艺' },
  { id: 'charm', name: '魅惑', base: 15, category: '社交' },
  { id: 'climb', name: '攀爬', base: 20, category: '行动' },
  { id: 'computer_use', name: '计算机使用', base: 5, category: '现代' },
  { id: 'credit_rating', name: '信用评级', base: 0, category: '社会' },
  { id: 'cthulhu_mythos', name: '克苏鲁神话', base: 0, category: '神话', locked: true },
  { id: 'disguise', name: '乔装', base: 5, category: '社交' },
  { id: 'dodge', name: '闪避', base: 'half_dex', category: '战斗' },
  { id: 'drive_auto', name: '汽车驾驶', base: 20, category: '行动' },
  { id: 'electrical_repair', name: '电气维修', base: 10, category: '技艺' },
  { id: 'fast_talk', name: '话术', base: 5, category: '社交' },
  { id: 'fighting_brawl', name: '斗殴', base: 25, category: '战斗' },
  { id: 'firearms_handgun', name: '射击（手枪）', base: 20, category: '战斗' },
  { id: 'firearms_rifle', name: '射击（步枪/霰弹枪）', base: 25, category: '战斗' },
  { id: 'first_aid', name: '急救', base: 30, category: '医疗' },
  { id: 'history', name: '历史', base: 5, category: '知识' },
  { id: 'intimidate', name: '恐吓', base: 15, category: '社交' },
  { id: 'jump', name: '跳跃', base: 20, category: '行动' },
  { id: 'law', name: '法律', base: 5, category: '知识' },
  { id: 'library_use', name: '图书馆使用', base: 20, category: '调查' },
  { id: 'listen', name: '聆听', base: 20, category: '调查' },
  { id: 'locksmith', name: '锁匠', base: 1, category: '技艺' },
  { id: 'mechanical_repair', name: '机械维修', base: 10, category: '技艺' },
  { id: 'medicine', name: '医学', base: 1, category: '医疗' },
  { id: 'natural_world', name: '博物学', base: 10, category: '知识' },
  { id: 'navigate', name: '导航', base: 10, category: '行动' },
  { id: 'occult', name: '神秘学', base: 5, category: '知识' },
  { id: 'operate_heavy_machinery', name: '操作重型机械', base: 1, category: '技艺' },
  { id: 'other_language', name: '外语（自选）', base: 1, category: '语言' },
  { id: 'own_language', name: '母语', base: 'edu', category: '语言' },
  { id: 'persuade', name: '说服', base: 10, category: '社交' },
  { id: 'psychology', name: '心理学', base: 10, category: '调查' },
  { id: 'psychoanalysis', name: '精神分析', base: 1, category: '医疗' },
  { id: 'ride', name: '骑术', base: 5, category: '行动' },
  { id: 'science_biology', name: '科学（生物学）', base: 1, category: '科学' },
  { id: 'science_chemistry', name: '科学（化学）', base: 1, category: '科学' },
  { id: 'science_geology', name: '科学（地质学）', base: 1, category: '科学' },
  { id: 'science_pharmacy', name: '科学（药学）', base: 1, category: '科学' },
  { id: 'science_physics', name: '科学（物理学）', base: 1, category: '科学' },
  { id: 'sleight_of_hand', name: '妙手', base: 10, category: '技艺' },
  { id: 'spot_hidden', name: '侦查', base: 25, category: '调查' },
  { id: 'stealth', name: '潜行', base: 20, category: '行动' },
  { id: 'survival', name: '生存（自选环境）', base: 10, category: '行动' },
  { id: 'swim', name: '游泳', base: 20, category: '行动' },
  { id: 'throw', name: '投掷', base: 20, category: '行动' },
  { id: 'track', name: '追踪', base: 10, category: '调查' },
]);

/**
 * Faithful typed port of frozen Single Player COC_OCCUPATIONS (src/scenarios/library.js).
 */
export const COC7_OCCUPATIONS: readonly Coc7OccupationDefinition[] = Object.freeze([
  {
    id: 'archaeologist',
    name: '考古学家',
    credit: [10, 40],
    formulas: [{ id: 'edu4', label: 'EDU × 4', terms: [['edu', 4]] }],
    fixedSkills: ['appraise', 'archaeology', 'history', 'other_language', 'library_use', 'spot_hidden', 'mechanical_repair'],
    choiceGroups: [{ label: '选择 1 项', choose: 1, skills: ['navigate', 'science_geology'] }],
    freeSkills: 0,
  },
  {
    id: 'author',
    name: '作家',
    credit: [9, 30],
    formulas: [{ id: 'edu4', label: 'EDU × 4', terms: [['edu', 4]] }],
    fixedSkills: ['art_literature', 'history', 'library_use', 'other_language', 'own_language', 'psychology'],
    choiceGroups: [{ label: '博物学或神秘学，选择 1 项', choose: 1, skills: ['natural_world', 'occult'] }],
    freeSkills: 1,
  },
  {
    id: 'cat_burglar',
    name: '飞贼',
    credit: [5, 40],
    formulas: [{ id: 'edu2dex2', label: 'EDU × 2 + DEX × 2', terms: [['edu', 2], ['dex', 2]] }],
    fixedSkills: ['appraise', 'climb', 'listen', 'locksmith', 'sleight_of_hand', 'stealth', 'spot_hidden'],
    choiceGroups: [{ label: '维修技能，选择 1 项', choose: 1, skills: ['electrical_repair', 'mechanical_repair'] }],
    freeSkills: 0,
  },
  {
    id: 'dilettante',
    name: '富家子弟',
    credit: [50, 99],
    formulas: [{ id: 'edu2app2', label: 'EDU × 2 + APP × 2', terms: [['edu', 2], ['app', 2]] }],
    fixedSkills: ['art_any', 'firearms_handgun', 'other_language', 'ride'],
    choiceGroups: [{ label: '社交技能，选择 1 项', choose: 1, skills: ['charm', 'fast_talk', 'intimidate', 'persuade'] }],
    freeSkills: 3,
  },
  {
    id: 'explorer',
    name: '探险家',
    credit: [55, 80],
    formulas: [
      { id: 'edu2app2', label: 'EDU × 2 + APP × 2', terms: [['edu', 2], ['app', 2]] },
      { id: 'edu2dex2', label: 'EDU × 2 + DEX × 2', terms: [['edu', 2], ['dex', 2]] },
      { id: 'edu2str2', label: 'EDU × 2 + STR × 2', terms: [['edu', 2], ['str', 2]] },
    ],
    fixedSkills: ['firearms_rifle', 'history', 'jump', 'natural_world', 'navigate', 'other_language', 'survival'],
    choiceGroups: [{ label: '攀爬或游泳，选择 1 项', choose: 1, skills: ['climb', 'swim'] }],
    freeSkills: 0,
  },
  {
    id: 'journalist',
    name: '调查记者',
    credit: [9, 30],
    formulas: [{ id: 'edu4', label: 'EDU × 4', terms: [['edu', 4]] }],
    fixedSkills: ['art_photography', 'history', 'library_use', 'own_language', 'psychology'],
    choiceGroups: [{ label: '社交技能，选择 1 项', choose: 1, skills: ['charm', 'fast_talk', 'intimidate', 'persuade'] }],
    freeSkills: 2,
  },
  {
    id: 'nurse',
    name: '护士',
    credit: [9, 30],
    formulas: [{ id: 'edu4', label: 'EDU × 4', terms: [['edu', 4]] }],
    fixedSkills: ['first_aid', 'listen', 'medicine', 'psychology', 'science_biology', 'science_chemistry', 'spot_hidden'],
    choiceGroups: [{ label: '社交技能，选择 1 项', choose: 1, skills: ['charm', 'fast_talk', 'intimidate', 'persuade'] }],
    freeSkills: 0,
  },
  {
    id: 'private_investigator',
    name: '私家侦探',
    credit: [9, 30],
    formulas: [
      { id: 'edu2dex2', label: 'EDU × 2 + DEX × 2', terms: [['edu', 2], ['dex', 2]] },
      { id: 'edu2str2', label: 'EDU × 2 + STR × 2', terms: [['edu', 2], ['str', 2]] },
    ],
    fixedSkills: ['art_photography', 'disguise', 'law', 'library_use', 'psychology', 'spot_hidden'],
    choiceGroups: [{ label: '社交技能，选择 1 项', choose: 1, skills: ['charm', 'fast_talk', 'intimidate', 'persuade'] }],
    freeSkills: 1,
  },
  {
    id: 'professor',
    name: '教授',
    credit: [20, 70],
    formulas: [{ id: 'edu4', label: 'EDU × 4', terms: [['edu', 4]] }],
    fixedSkills: ['library_use', 'other_language', 'own_language', 'psychology'],
    choiceGroups: [],
    freeSkills: 4,
  },
  {
    id: 'soldier',
    name: '士兵',
    credit: [9, 30],
    formulas: [
      { id: 'edu2dex2', label: 'EDU × 2 + DEX × 2', terms: [['edu', 2], ['dex', 2]] },
      { id: 'edu2str2', label: 'EDU × 2 + STR × 2', terms: [['edu', 2], ['str', 2]] },
    ],
    fixedSkills: ['dodge', 'fighting_brawl', 'firearms_rifle', 'stealth', 'survival'],
    choiceGroups: [
      { label: '攀爬或游泳，选择 1 项', choose: 1, skills: ['climb', 'swim'] },
      { label: '支援技能，选择 2 项', choose: 2, skills: ['first_aid', 'mechanical_repair', 'other_language'] },
    ],
    freeSkills: 0,
  },
  {
    id: 'custom',
    name: '自定义职业',
    credit: [0, 99],
    formulas: [{ id: 'edu4', label: 'EDU × 4', terms: [['edu', 4]] }],
    fixedSkills: [],
    choiceGroups: [],
    freeSkills: 8,
  },
]);

export const COC7_SKILL_MAP: Readonly<Record<string, Coc7SkillDefinition>> = Object.freeze(
  Object.fromEntries(COC7_SKILL_DEFINITIONS.map((skill) => [skill.id, skill])),
);

export const COC7_OCCUPATION_MAP: Readonly<Record<string, Coc7OccupationDefinition>> = Object.freeze(
  Object.fromEntries(COC7_OCCUPATIONS.map((occ) => [occ.id, occ])),
);

export const COC7_SKILL_CATEGORIES: readonly string[] = Object.freeze(
  Array.from(new Set(COC7_SKILL_DEFINITIONS.map((skill) => skill.category))),
);

export const COC7_FREE_CHOICE_SKILL_IDS: readonly string[] = Object.freeze(
  COC7_SKILL_DEFINITIONS
    .filter((skill) => !skill.locked && skill.id !== COC7_CREDIT_RATING_ID)
    .map((skill) => skill.id),
);

export function getCoc7AttributeTotal(attributes: Coc7Attributes): number {
  return COC7_ATTRIBUTE_KEYS.reduce((sum, key) => sum + Math.trunc(Number(attributes[key] || 0)), 0);
}

export function computeCoc7DerivedPreview(attributes: Coc7Attributes): Coc7InitialDerivedStats {
  const maxHp = Math.floor((Math.trunc(Number(attributes.con || 0)) + Math.trunc(Number(attributes.siz || 0))) / 10);
  const initialSan = Math.trunc(Number(attributes.pow || 0));
  return {
    initialHp: maxHp,
    maxHp,
    initialSan,
    maxSan: COC7_MAX_SAN,
  };
}

export function getCoc7SkillBase(skillId: string, attributes: Coc7Attributes): number {
  const skill = COC7_SKILL_MAP[skillId];
  if (!skill) {
    return 0;
  }

  if (skill.base === 'half_dex') {
    return Math.floor(Math.trunc(Number(attributes.dex || 0)) / 2);
  }

  if (skill.base === 'edu') {
    return Math.trunc(Number(attributes.edu || 0));
  }

  return skill.base;
}

export function calculateCoc7OccupationPoints(
  occupation: Coc7OccupationDefinition,
  formulaId: string,
  attributes: Coc7Attributes,
): number {
  const formula = occupation.formulas.find((item) => item.id === formulaId) ?? occupation.formulas[0];
  return formula.terms.reduce(
    (sum, [key, multiplier]) => sum + Math.trunc(Number(attributes[key] || 0)) * multiplier,
    0,
  );
}

export function calculateCoc7InterestPoints(attributes: Coc7Attributes): number {
  return Math.trunc(Number(attributes.int || 0)) * 2;
}

export function getCoc7OccupationSkillIds(
  occupation: Coc7OccupationDefinition,
  choices: readonly string[],
): string[] {
  return Array.from(new Set([...occupation.fixedSkills, ...choices, COC7_CREDIT_RATING_ID]));
}

export function mapCoc7SkillIdToRuntimeKey(skillId: string): string {
  return skillId === COC7_SPOT_HIDDEN_ID ? COC7_RUNTIME_SPOT_HIDDEN_KEY : skillId;
}

export function buildDefaultOccupationChoices(
  occupation: Coc7OccupationDefinition,
  previous: readonly string[] = [],
): string[] {
  const used = new Set<string>(occupation.fixedSkills);
  const result: string[] = [];
  let cursor = 0;

  const pick = (options: readonly string[]): string => {
    const preferred = previous[cursor++];
    const chosen = preferred && options.includes(preferred) && !used.has(preferred)
      ? preferred
      : (options.find((id) => !used.has(id)) ?? options[0] ?? '');
    if (chosen) {
      used.add(chosen);
    }
    return chosen;
  };

  for (const group of occupation.choiceGroups) {
    for (let slot = 0; slot < group.choose; slot++) {
      result.push(pick(group.skills));
    }
  }

  for (let slot = 0; slot < occupation.freeSkills; slot++) {
    result.push(pick(COC7_FREE_CHOICE_SKILL_IDS));
  }

  return result;
}

export interface SkillPointPair {
  occupationPoints: number;
  interestPoints: number;
}

/**
 * Pure deterministic port of SP autoAllocate() for client preview convenience.
 * Final legality is always verified by the server.
 */
export function buildAutoAllocatedSkillMap(
  attributes: Coc7Attributes,
  occupation: Coc7OccupationDefinition,
  formulaId: string,
  choices: readonly string[],
  houseRules: Coc7HouseRules = COC7_DEFAULT_HOUSE_RULES,
): { allocations: Record<string, SkillPointPair>; unallocatedOccupation: number; unallocatedInterest: number } {
  const allocations: Record<string, SkillPointPair> = {};
  for (const def of COC7_SKILL_DEFINITIONS) {
    allocations[def.id] = { occupationPoints: 0, interestPoints: 0 };
  }

  const occupationIds = getCoc7OccupationSkillIds(occupation, choices);
  const occupationIdSet = new Set(occupationIds);
  let remainingOcc = calculateCoc7OccupationPoints(occupation, formulaId, attributes);

  const creditBase = getCoc7SkillBase(COC7_CREDIT_RATING_ID, attributes);
  const creditCap = Math.max(creditBase, houseRules.occupationSkillCap);
  const creditNeed = Math.min(Math.max(0, occupation.credit[0] - creditBase), Math.max(0, creditCap - creditBase), remainingOcc);
  allocations[COC7_CREDIT_RATING_ID].occupationPoints = creditNeed;
  remainingOcc -= creditNeed;

  const nonCreditOccIds = occupationIds.filter((id) => id !== COC7_CREDIT_RATING_ID);
  while (remainingOcc > 0) {
    let changed = false;
    for (const id of nonCreditOccIds) {
      const def = COC7_SKILL_MAP[id];
      if (!def || def.locked) continue;
      const base = getCoc7SkillBase(id, attributes);
      const cap = Math.max(base, houseRules.occupationSkillCap);
      const current = allocations[id].occupationPoints;
      const capacity = cap - base - current;
      if (capacity > 0) {
        const add = Math.min(5, capacity, remainingOcc);
        allocations[id].occupationPoints += add;
        remainingOcc -= add;
        changed = true;
        if (remainingOcc === 0) break;
      }
    }
    if (!changed) break;
  }

  let remainingInt = calculateCoc7InterestPoints(attributes);
  const preferredInterest = [
    'spot_hidden',
    'listen',
    'first_aid',
    'stealth',
    'persuade',
    'mechanical_repair',
    'occult',
    'navigate',
  ];
  const orderedInterestIds = Array.from(
    new Set([...preferredInterest, ...COC7_SKILL_DEFINITIONS.map((skill) => skill.id)]),
  ).filter((id) => !COC7_SKILL_MAP[id]?.locked);

  while (remainingInt > 0) {
    let changed = false;
    for (const id of orderedInterestIds) {
      const base = getCoc7SkillBase(id, attributes);
      const isOcc = occupationIdSet.has(id);
      const cap = Math.max(base, isOcc ? houseRules.occupationSkillCap : houseRules.nonOccupationSkillCap);
      const used = allocations[id].occupationPoints + allocations[id].interestPoints;
      const capacity = cap - base - used;
      if (capacity > 0) {
        const add = Math.min(5, capacity, remainingInt);
        allocations[id].interestPoints += add;
        remainingInt -= add;
        changed = true;
        if (remainingInt === 0) break;
      }
    }
    if (!changed) break;
  }

  return {
    allocations,
    unallocatedOccupation: remainingOcc,
    unallocatedInterest: remainingInt,
  };
}

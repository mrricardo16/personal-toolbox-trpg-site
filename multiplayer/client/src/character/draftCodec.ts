import {
  CHARACTER_SHEET_SCHEMA_VERSION,
  CHARACTER_SHEET_SYSTEM,
  type CharacterSheetDraftV1,
  type Coc7Attributes,
  type CreationMethod,
  type SkillAllocationDraft,
} from './contracts';
import { COC7_ATTRIBUTE_KEYS } from './catalog';

export const MAX_DRAFT_JSON_BYTES = 65_536;
export const MAX_DRAFT_JSON_DEPTH = 16;

const DANGEROUS_KEYS = new Set(['__proto__', 'prototype', 'constructor']);
const ALLOWED_ROOT_KEYS = new Set([
  'schemaVersion',
  'system',
  'profile',
  'creationMethod',
  'attributes',
  'luck',
  'occupationId',
  'occupationFormulaId',
  'occupationChoices',
  'allocations',
]);
const ALLOWED_PROFILE_KEYS = new Set(['name', 'age', 'background']);
const ALLOWED_ATTRIBUTE_KEYS = new Set<string>(COC7_ATTRIBUTE_KEYS);
const ALLOWED_ALLOCATION_KEYS = new Set(['skillId', 'occupationPoints', 'interestPoints']);

export type DraftImportResult =
  | {
    readonly ok: true;
    readonly draft: CharacterSheetDraftV1;
    readonly importedFromLegacySp: boolean;
    readonly warnings: readonly string[];
  }
  | {
    readonly ok: false;
    readonly error: string;
  };

/**
 * Exports a clean, portable CharacterSheetV1 draft JSON document.
 * Strips server roll tickets, derived HP/SAN, skill totals, and owner/room identities.
 */
export function exportCharacterDraftJson(draft: CharacterSheetDraftV1): string {
  const portable = {
    schemaVersion: CHARACTER_SHEET_SCHEMA_VERSION,
    system: CHARACTER_SHEET_SYSTEM,
    profile: {
      name: draft.profile.name,
      age: draft.profile.age,
      background: draft.profile.background,
    },
    creationMethod: draft.creationMethod,
    attributes: {
      str: draft.attributes.str,
      con: draft.attributes.con,
      siz: draft.attributes.siz,
      dex: draft.attributes.dex,
      app: draft.attributes.app,
      int: draft.attributes.int,
      pow: draft.attributes.pow,
      edu: draft.attributes.edu,
    },
    luck: draft.luck,
    occupationId: draft.occupationId,
    occupationFormulaId: draft.occupationFormulaId,
    occupationChoices: [...draft.occupationChoices],
    allocations: draft.allocations
      .filter((item) => item.occupationPoints !== 0 || item.interestPoints !== 0)
      .map((item) => ({
        skillId: item.skillId,
        occupationPoints: item.occupationPoints,
        interestPoints: item.interestPoints,
      })),
  };

  return JSON.stringify(portable, null, 2);
}

function isPlainRecord(value: unknown): value is Record<string, unknown> {
  if (!value || typeof value !== 'object' || Array.isArray(value)) {
    return false;
  }
  const proto = Object.getPrototypeOf(value);
  return proto === Object.prototype || proto === null;
}

function inspectRawDangerousKeys(rawJson: string): string | null {
  if (/"(?:__proto__|prototype|constructor)"\s*:/.test(rawJson)) {
    return '导入 JSON 包含禁止使用的危险键名。';
  }
  return null;
}

function inspectTreeBounds(root: unknown): string | null {
  const stack: Array<{ value: unknown; depth: number }> = [{ value: root, depth: 0 }];
  let nodes = 0;

  while (stack.length > 0) {
    const current = stack.pop()!;
    nodes += 1;
    if (nodes > 4096) {
      return '导入 JSON 节点数量超出限制。';
    }
    if (current.depth > MAX_DRAFT_JSON_DEPTH) {
      return `导入 JSON 嵌套深度超过 ${MAX_DRAFT_JSON_DEPTH} 层限制。`;
    }
    if (Array.isArray(current.value)) {
      for (const item of current.value) {
        stack.push({ value: item, depth: current.depth + 1 });
      }
    } else if (isPlainRecord(current.value)) {
      for (const key of Object.keys(current.value)) {
        if (DANGEROUS_KEYS.has(key)) {
          return `导入 JSON 包含危险键名：${key}。`;
        }
        stack.push({ value: current.value[key], depth: current.depth + 1 });
      }
    }
  }

  return null;
}

function isSafeInteger(value: unknown): value is number {
  return typeof value === 'number' && Number.isInteger(value) && Number.isSafeInteger(value);
}

function readAttributes(value: unknown): Coc7Attributes | null {
  if (!isPlainRecord(value)) {
    return null;
  }
  const result: Partial<Coc7Attributes> = {};
  for (const key of COC7_ATTRIBUTE_KEYS) {
    const raw = value[key];
    if (!isSafeInteger(raw)) {
      return null;
    }
    result[key] = raw;
  }
  return result as Coc7Attributes;
}

function looksLikeLegacySp(root: Record<string, unknown>): boolean {
  if (isPlainRecord(root.state) && isPlainRecord(root.state.character)) {
    return true;
  }
  return !('schemaVersion' in root) && root.system === CHARACTER_SHEET_SYSTEM && ('skills' in root || 'name' in root);
}

function parseStrictV1(root: Record<string, unknown>): DraftImportResult {
  for (const key of Object.keys(root)) {
    if (!ALLOWED_ROOT_KEYS.has(key)) {
      return { ok: false, error: `草案 JSON 包含不受支持或禁止伪造的字段：${key}。` };
    }
  }

  if (root.schemaVersion !== CHARACTER_SHEET_SCHEMA_VERSION) {
    return { ok: false, error: `不支持的 schemaVersion：${String(root.schemaVersion)}，当前仅支持 1。` };
  }
  if (root.system !== CHARACTER_SHEET_SYSTEM) {
    return { ok: false, error: `不支持的规则系统：${String(root.system)}，当前仅支持 coc7。` };
  }

  if (!isPlainRecord(root.profile)) {
    return { ok: false, error: '缺少有效的 profile 对象。' };
  }
  for (const key of Object.keys(root.profile)) {
    if (!ALLOWED_PROFILE_KEYS.has(key)) {
      return { ok: false, error: `profile 包含未定义字段：${key}。` };
    }
  }
  if (typeof root.profile.name !== 'string' || !isSafeInteger(root.profile.age)) {
    return { ok: false, error: 'profile.name 必须为字符串且 profile.age 必须为整数。' };
  }
  const background = root.profile.background === undefined || root.profile.background === null
    ? ''
    : root.profile.background;
  if (typeof background !== 'string') {
    return { ok: false, error: 'profile.background 必须为字符串。' };
  }

  if (root.creationMethod !== 'coc5' && root.creationMethod !== 'pointbuy480') {
    return { ok: false, error: `不支持的创角方式：${String(root.creationMethod)}。` };
  }

  if (!isPlainRecord(root.attributes)) {
    return { ok: false, error: '缺少有效的 attributes 对象。' };
  }
  for (const key of Object.keys(root.attributes)) {
    if (!ALLOWED_ATTRIBUTE_KEYS.has(key)) {
      return { ok: false, error: `attributes 包含未定义字段：${key}。` };
    }
  }
  const attributes = readAttributes(root.attributes);
  if (!attributes) {
    return { ok: false, error: '八项基础属性必须全部为整数。' };
  }

  if (!isSafeInteger(root.luck)) {
    return { ok: false, error: 'luck 必须为整数。' };
  }
  if (typeof root.occupationId !== 'string' || typeof root.occupationFormulaId !== 'string') {
    return { ok: false, error: 'occupationId 与 occupationFormulaId 必须为字符串。' };
  }

  if (!Array.isArray(root.occupationChoices) || !root.occupationChoices.every((item) => typeof item === 'string')) {
    return { ok: false, error: 'occupationChoices 必须为字符串数组。' };
  }

  if (!Array.isArray(root.allocations)) {
    return { ok: false, error: 'allocations 必须为数组。' };
  }
  const allocations: SkillAllocationDraft[] = [];
  for (let i = 0; i < root.allocations.length; i++) {
    const entry = root.allocations[i];
    if (!isPlainRecord(entry)) {
      return { ok: false, error: `allocations[${i}] 必须为对象。` };
    }
    for (const key of Object.keys(entry)) {
      if (!ALLOWED_ALLOCATION_KEYS.has(key)) {
        return { ok: false, error: `allocations[${i}] 包含未定义字段：${key}。` };
      }
    }
    if (
      typeof entry.skillId !== 'string'
      || !isSafeInteger(entry.occupationPoints)
      || !isSafeInteger(entry.interestPoints)
    ) {
      return { ok: false, error: `allocations[${i}] 字段格式无效。` };
    }
    allocations.push({
      skillId: entry.skillId,
      occupationPoints: entry.occupationPoints,
      interestPoints: entry.interestPoints,
    });
  }

  const warnings: string[] = [];
  if (root.creationMethod === 'coc5') {
    warnings.push('导入草案为天命五选一（coc5）模式且不含服务端掷骰票据，提交前须重新向服务端掷骰或切换为合法 480 购点。');
  }

  return {
    ok: true,
    importedFromLegacySp: false,
    warnings,
    draft: {
      schemaVersion: CHARACTER_SHEET_SCHEMA_VERSION,
      system: CHARACTER_SHEET_SYSTEM,
      profile: {
        name: root.profile.name,
        age: root.profile.age,
        background,
      },
      creationMethod: root.creationMethod,
      attributes,
      luck: root.luck,
      occupationId: root.occupationId,
      occupationFormulaId: root.occupationFormulaId,
      occupationChoices: [...root.occupationChoices],
      allocations,
      coc5Selection: null,
      luckTicketId: null,
    },
  };
}

function convertLegacySp(root: Record<string, unknown>): DraftImportResult {
  let source = root;
  if (isPlainRecord(root.state) && isPlainRecord(root.state.character)) {
    if (!isSafeInteger(root.schemaVersion) || root.schemaVersion < 1 || root.schemaVersion > 8) {
      return { ok: false, error: '不支持的旧版单人存档 schemaVersion（仅支持 1～8）。' };
    }
    source = root.state.character;
  }

  if (source.system !== CHARACTER_SHEET_SYSTEM) {
    return { ok: false, error: '旧版导入仅支持 system=coc7 角色卡。' };
  }
  if (typeof source.name !== 'string' || !isSafeInteger(source.age)) {
    return { ok: false, error: '旧版角色卡缺少有效的姓名或年龄。' };
  }
  const background = source.background === undefined || source.background === null ? '' : source.background;
  if (typeof background !== 'string') {
    return { ok: false, error: '旧版角色卡背景字段无效。' };
  }
  const attributes = readAttributes(source.attributes);
  if (!attributes) {
    return { ok: false, error: '旧版角色卡缺少有效的八项基础属性。' };
  }
  if (!isSafeInteger(source.luck)) {
    return { ok: false, error: '旧版角色卡缺少有效的整数幸运值。' };
  }

  const methodRaw = source.creationMethod ?? 'coc5';
  if (methodRaw !== 'coc5' && methodRaw !== 'pointbuy480') {
    return { ok: false, error: `旧版角色卡创角方式不受支持：${String(methodRaw)}。` };
  }
  const creationMethod: CreationMethod = methodRaw;

  if (typeof source.occupationId !== 'string' || typeof source.occupationFormulaId !== 'string') {
    return { ok: false, error: '旧版角色卡缺少职业模板或公式标识。' };
  }
  if (!Array.isArray(source.occupationChoices) || !source.occupationChoices.every((item) => typeof item === 'string')) {
    return { ok: false, error: '旧版角色卡职业自选技能无效。' };
  }
  if (!Array.isArray(source.skills)) {
    return { ok: false, error: '旧版角色卡缺少 skills 数组。' };
  }

  const allocations: SkillAllocationDraft[] = [];
  for (let i = 0; i < source.skills.length; i++) {
    const item = source.skills[i];
    if (!isPlainRecord(item) || typeof item.id !== 'string') {
      return { ok: false, error: `旧版角色卡 skills[${i}] 格式无效。` };
    }
    if (!isSafeInteger(item.occupationPoints) || !isSafeInteger(item.interestPoints)) {
      return { ok: false, error: `旧版角色卡 skills[${i}] 缺少整数职业点或兴趣点。` };
    }
    if (item.occupationPoints !== 0 || item.interestPoints !== 0) {
      allocations.push({
        skillId: item.id,
        occupationPoints: item.occupationPoints,
        interestPoints: item.interestPoints,
      });
    }
  }

  const warnings: string[] = [
    '已将旧版单人 CoC7 角色卡转换为 CharacterSheetV1 草案；原有衍生值与运行期 HP/SAN 已剥离，需由服务端重新校验计算。',
  ];
  if (creationMethod === 'coc5') {
    warnings.push('旧版单人掷骰属性不可绕过服务端创角策略；提交前需向服务端重新掷骰或调整为合法 480 购点。');
  }

  return {
    ok: true,
    importedFromLegacySp: true,
    warnings,
    draft: {
      schemaVersion: CHARACTER_SHEET_SCHEMA_VERSION,
      system: CHARACTER_SHEET_SYSTEM,
      profile: {
        name: source.name,
        age: source.age,
        background,
      },
      creationMethod,
      attributes,
      luck: source.luck,
      occupationId: source.occupationId,
      occupationFormulaId: source.occupationFormulaId,
      occupationChoices: [...source.occupationChoices],
      allocations,
      coc5Selection: null,
      luckTicketId: null,
    },
  };
}

/**
 * Safely imports either a CharacterSheetV1 draft JSON or a legacy Single Player CoC7 character/save JSON.
 * Never trusts or fabricates roll tickets; imported data remains an unvalidated draft until server validation succeeds.
 */
export function importCharacterDraftJson(rawJson: string): DraftImportResult {
  const trimmed = rawJson.trim();
  if (!trimmed) {
    return { ok: false, error: '导入的 JSON 内容不能为空。' };
  }

  const byteLength = new TextEncoder().encode(trimmed).length;
  if (byteLength > MAX_DRAFT_JSON_BYTES) {
    return { ok: false, error: `导入 JSON 超过最大体积限制（${MAX_DRAFT_JSON_BYTES} 字节）。` };
  }

  const rawDangerError = inspectRawDangerousKeys(trimmed);
  if (rawDangerError) {
    return { ok: false, error: rawDangerError };
  }

  let parsed: unknown;
  try {
    parsed = JSON.parse(trimmed);
  } catch {
    return { ok: false, error: 'JSON 解析失败，请检查语法。' };
  }

  if (!isPlainRecord(parsed)) {
    return { ok: false, error: '角色卡 JSON 顶层必须是对象。' };
  }

  const boundsError = inspectTreeBounds(parsed);
  if (boundsError) {
    return { ok: false, error: boundsError };
  }

  if (looksLikeLegacySp(parsed)) {
    return convertLegacySp(parsed);
  }

  return parseStrictV1(parsed);
}

import { describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { readFileSync, readdirSync } from 'node:fs';
import { resolve } from 'node:path';
import Coc7CharacterEditor from './Coc7CharacterEditor.vue';
import {
  COC7_FREE_CHOICE_SKILL_IDS,
  COC7_OCCUPATIONS,
  COC7_OCCUPATION_MAP,
  COC7_SKILL_DEFINITIONS,
  calculateCoc7InterestPoints,
  calculateCoc7OccupationPoints,
  computeCoc7DerivedPreview,
  getCoc7SkillBase,
  mapCoc7SkillIdToRuntimeKey,
} from './catalog';
import {
  MAX_DRAFT_JSON_BYTES,
  exportCharacterDraftJson,
  importCharacterDraftJson,
} from './draftCodec';
import type {
  CharacterCreationServiceAdapter,
  CharacterSheetDraftV1,
  Coc5RollTicketSnapshot,
  LuckRollTicketSnapshot,
  ValidatedCharacterSheetV1,
} from './contracts';

function extractSpConstJson(source: string, constName: string): unknown {
  const regex = new RegExp(`const\\s+${constName}\\s*=\\s*(\\[[^\\r\\n]+\\]);`);
  const match = source.match(regex);
  if (!match) {
    throw new Error(`Could not locate ${constName} in frozen SP src/scenarios/library.js`);
  }
  return JSON.parse(match[1]);
}

function createMockValidatedSheet(draft: CharacterSheetDraftV1): ValidatedCharacterSheetV1 {
  const occ = COC7_OCCUPATION_MAP[draft.occupationId] ?? COC7_OCCUPATION_MAP.custom;
  const formula = occ.formulas.find((f) => f.id === draft.occupationFormulaId) ?? occ.formulas[0];
  const derived = computeCoc7DerivedPreview(draft.attributes);
  const attributeTotal = Object.values(draft.attributes).reduce((sum, v) => sum + v, 0);
  const occupationTotal = calculateCoc7OccupationPoints(occ, formula.id, draft.attributes);
  const interestTotal = calculateCoc7InterestPoints(draft.attributes);

  return {
    schemaVersion: 1,
    system: 'coc7',
    roomId: '11111111-1111-1111-1111-111111111111',
    ownerPlayerId: '22222222-2222-2222-2222-222222222222',
    profile: { ...draft.profile },
    creationMethod: draft.creationMethod,
    attributes: { ...draft.attributes },
    attributeTotal,
    luck: draft.luck,
    derived,
    occupationId: occ.id,
    occupationName: occ.name,
    occupationFormulaId: formula.id,
    occupationFormulaLabel: formula.label,
    creditMin: occ.credit[0],
    creditMax: occ.credit[1],
    occupationChoices: [...draft.occupationChoices],
    occupationSkillIds: [...occ.fixedSkills, ...draft.occupationChoices, 'credit_rating'],
    skills: [],
    skillPointPools: {
      occupationTotal,
      occupationSpent: occupationTotal,
      interestTotal,
      interestSpent: interestTotal,
      occupationCap: 80,
      nonOccupationCap: 60,
    },
    provenance: {
      creationMethod: draft.creationMethod,
      validatedAtUtc: '2026-12-02T12:00:00Z',
      coc5TicketId: draft.coc5Selection?.ticketId ?? null,
      coc5CandidateIndex: draft.coc5Selection?.candidateIndex ?? null,
      luckTicketId: draft.coc5Selection?.luckTicketId ?? draft.luckTicketId ?? null,
      importedFromLegacySp: false,
    },
  };
}

function createSampleCoc5Ticket(): Coc5RollTicketSnapshot {
  const baseAttrs = { str: 50, con: 50, siz: 60, dex: 50, app: 50, int: 70, pow: 70, edu: 80 };
  return {
    ticketId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
    issuedAtUtc: '2026-12-02T12:00:00Z',
    expiresAtUtc: '2026-12-02T12:30:00Z',
    candidates: [
      { index: 0, attributes: { ...baseAttrs, str: 45 }, luck: 45, attributeTotal: 475 },
      { index: 1, attributes: { ...baseAttrs, str: 55 }, luck: 50, attributeTotal: 485 },
      { index: 2, attributes: { ...baseAttrs, str: 65, con: 60 }, luck: 60, attributeTotal: 505 },
      { index: 3, attributes: { ...baseAttrs, dex: 60 }, luck: 55, attributeTotal: 490 },
      { index: 4, attributes: { ...baseAttrs, pow: 75 }, luck: 70, attributeTotal: 485 },
    ],
  };
}

describe('Phase 4C CoC7 catalog parity, formulas, and runtime key mapping', () => {
  it('matches frozen Single Player COC_SKILL_DEFINITIONS and COC_OCCUPATIONS exactly', () => {
    const libraryPath = resolve(process.cwd(), '..', '..', 'src', 'scenarios', 'library.js');
    const source = readFileSync(libraryPath, 'utf8');

    const spSkills = extractSpConstJson(source, 'COC_SKILL_DEFINITIONS');
    const spOccupations = extractSpConstJson(source, 'COC_OCCUPATIONS');

    expect(COC7_SKILL_DEFINITIONS).toHaveLength(52);
    expect(COC7_SKILL_DEFINITIONS).toEqual(spSkills);

    expect(COC7_OCCUPATIONS).toHaveLength(11);
    expect(COC7_OCCUPATIONS).toEqual(spOccupations);

    expect(COC7_FREE_CHOICE_SKILL_IDS).not.toContain('cthulhu_mythos');
    expect(COC7_FREE_CHOICE_SKILL_IDS).not.toContain('credit_rating');
  });

  it('computes derived stats, dynamic skill bases, formulas, and runtime key mapping accurately', () => {
    const attrs = { str: 55, con: 65, siz: 60, dex: 55, app: 45, int: 70, pow: 65, edu: 75 };
    expect(computeCoc7DerivedPreview(attrs)).toEqual({
      initialHp: 12,
      maxHp: 12,
      initialSan: 65,
      maxSan: 99,
    });
    expect(getCoc7SkillBase('dodge', attrs)).toBe(27);
    expect(getCoc7SkillBase('own_language', attrs)).toBe(75);
    expect(getCoc7SkillBase('spot_hidden', attrs)).toBe(25);
    expect(calculateCoc7OccupationPoints(COC7_OCCUPATION_MAP.explorer, 'edu2app2', attrs)).toBe(240);
    expect(calculateCoc7OccupationPoints(COC7_OCCUPATION_MAP.explorer, 'edu2dex2', attrs)).toBe(260);
    expect(calculateCoc7OccupationPoints(COC7_OCCUPATION_MAP.explorer, 'edu2str2', attrs)).toBe(260);
    expect(calculateCoc7InterestPoints(attrs)).toBe(140);

    expect(mapCoc7SkillIdToRuntimeKey('spot_hidden')).toBe('spotHidden');
    expect(mapCoc7SkillIdToRuntimeKey('fighting_brawl')).toBe('fighting_brawl');
    expect(mapCoc7SkillIdToRuntimeKey('library_use')).toBe('library_use');
  });
});

describe('Phase 4C draft JSON export/import codec', () => {
  it('exports portable CharacterSheetV1 without tickets or derived/owner fields and round-trips cleanly', () => {
    const draft: CharacterSheetDraftV1 = {
      schemaVersion: 1,
      system: 'coc7',
      profile: { name: '沈默', age: 28, background: '巡捕房旧档案员。' },
      creationMethod: 'pointbuy480',
      attributes: { str: 50, con: 50, siz: 60, dex: 50, app: 50, int: 70, pow: 70, edu: 80 },
      luck: 55,
      occupationId: 'private_investigator',
      occupationFormulaId: 'edu2dex2',
      occupationChoices: ['persuade', 'listen'],
      allocations: [
        { skillId: 'credit_rating', occupationPoints: 20, interestPoints: 0 },
        { skillId: 'spot_hidden', occupationPoints: 55, interestPoints: 0 },
      ],
      coc5Selection: { ticketId: 'should-be-stripped', candidateIndex: 0 },
      luckTicketId: 'should-also-be-stripped',
    };

    const json = exportCharacterDraftJson(draft);
    expect(json).not.toContain('coc5Selection');
    expect(json).not.toContain('luckTicketId');
    expect(json).not.toContain('ownerPlayerId');
    expect(json).not.toContain('maxHp');

    const imported = importCharacterDraftJson(json);
    expect(imported.ok).toBe(true);
    if (imported.ok) {
      expect(imported.importedFromLegacySp).toBe(false);
      expect(imported.draft.profile.name).toBe('沈默');
      expect(imported.draft.coc5Selection).toBeNull();
      expect(imported.draft.luckTicketId).toBeNull();
    }
  });

  it('rejects malformed, oversized, dangerous-key, and smuggled-field JSON payloads', () => {
    expect(importCharacterDraftJson('{broken').ok).toBe(false);
    expect(importCharacterDraftJson('[]').ok).toBe(false);
    expect(importCharacterDraftJson('{"__proto__":{},"schemaVersion":1}').ok).toBe(false);
    expect(importCharacterDraftJson(`{"a":"${'x'.repeat(MAX_DRAFT_JSON_BYTES + 20)}"}`).ok).toBe(false);

    const smuggled = JSON.stringify({
      schemaVersion: 1,
      system: 'coc7',
      profile: { name: '测试', age: 25, background: '' },
      creationMethod: 'pointbuy480',
      attributes: { str: 50, con: 50, siz: 60, dex: 50, app: 50, int: 70, pow: 70, edu: 80 },
      luck: 50,
      occupationId: 'private_investigator',
      occupationFormulaId: 'edu2dex2',
      occupationChoices: ['persuade', 'listen'],
      allocations: [],
      ownerPlayerId: '22222222-2222-2222-2222-222222222222',
    });
    expect(importCharacterDraftJson(smuggled).ok).toBe(false);
  });

  it('converts legacy Single Player CoC7 save envelope while stripping runtime values and warning on coc5', () => {
    const legacySave = JSON.stringify({
      schemaVersion: 8,
      state: {
        character: {
          system: 'coc7',
          name: '林婉清',
          age: 26,
          background: '旧单人调查员',
          creationMethod: 'coc5',
          hp: 99,
          maxHp: 99,
          san: 10,
          luck: 60,
          occupationId: 'author',
          occupationFormulaId: 'edu4',
          occupationChoices: ['occult', 'spot_hidden'],
          attributes: { str: 50, con: 50, siz: 60, dex: 50, app: 50, int: 70, pow: 70, edu: 80 },
          skills: [
            { id: 'credit_rating', occupationPoints: 15, interestPoints: 0, value: 15 },
            { id: 'spot_hidden', occupationPoints: 50, interestPoints: 0, value: 75 },
          ],
        },
      },
    });

    const imported = importCharacterDraftJson(legacySave);
    expect(imported.ok).toBe(true);
    if (imported.ok) {
      expect(imported.importedFromLegacySp).toBe(true);
      expect(imported.warnings.length).toBeGreaterThanOrEqual(2);
      expect(imported.draft.coc5Selection).toBeNull();
      expect(imported.draft.allocations).toEqual([
        { skillId: 'credit_rating', occupationPoints: 15, interestPoints: 0 },
        { skillId: 'spot_hidden', occupationPoints: 50, interestPoints: 0 },
      ]);
    }
  });
});

describe('Coc7CharacterEditor standalone Vue component', () => {
  it('handles 480 point-buy, occupation switching, auto-allocation, cap preservation, and clean server payload submission', async () => {
    const submitDraft = vi.fn(async (draft: CharacterSheetDraftV1) => ({
      ok: true as const,
      sheet: createMockValidatedSheet(draft),
    }));
    const adapter: CharacterCreationServiceAdapter = {
      rollCoc5: vi.fn(),
      rollLuck: vi.fn(),
      submitDraft,
    };

    const wrapper = mount(Coc7CharacterEditor, { props: { adapter } });

    await wrapper.get('[data-testid="input-name"]').setValue('周明远');
    await wrapper.get('[data-testid="input-age"]').setValue('31');
    await wrapper.get('[data-testid="btn-fill-480"]').trigger('click');

    expect((wrapper.get('[data-testid="preview-attr-total"]').element as HTMLInputElement).value).toBe('480');
    expect((wrapper.get('[data-testid="preview-max-hp"]').element as HTMLInputElement).value).toBe('11');
    expect((wrapper.get('[data-testid="preview-initial-san"]').element as HTMLInputElement).value).toBe('70');

    // Switch occupation archaeologist -> cat_burglar -> private_investigator and confirm choice updates
    await wrapper.get('[data-testid="select-occupation"]').setValue('archaeologist');
    await flushPromises();
    expect((wrapper.get('[data-testid="credit-range"]').element as HTMLInputElement).value).toBe('10～40');

    await wrapper.get('[data-testid="select-occupation"]').setValue('cat_burglar');
    await flushPromises();
    expect((wrapper.get('[data-testid="credit-range"]').element as HTMLInputElement).value).toBe('5～40');
    expect((wrapper.get('[data-testid="occ-choice-0"]').element as HTMLSelectElement).value).toBe('electrical_repair');

    await wrapper.get('[data-testid="select-occupation"]').setValue('private_investigator');
    await flushPromises();

    // Verify locked cthulhu_mythos inputs are disabled
    expect((wrapper.get('[data-testid="skill-occ-cthulhu_mythos"]').element as HTMLInputElement).disabled).toBe(true);
    expect((wrapper.get('[data-testid="skill-int-cthulhu_mythos"]').element as HTMLInputElement).disabled).toBe(true);

    // Base above cap preserved: set edu=90, str=40 (still 480) -> own_language base 90, cap 90
    await wrapper.get('[data-testid="attr-str"]').setValue('40');
    await wrapper.get('[data-testid="attr-edu"]').setValue('90');
    expect(wrapper.get('[data-testid="skill-base-own_language"]').text()).toBe('90');
    expect(wrapper.get('[data-testid="skill-cap-own_language"]').text()).toBe('90');

    await wrapper.get('[data-testid="btn-auto-allocate"]').trigger('click');
    expect(wrapper.get('[data-testid="occ-budget"]').text()).toContain('剩余 0');
    expect(wrapper.get('[data-testid="int-budget"]').text()).toContain('剩余 0');

    await wrapper.get('form').trigger('submit');
    await flushPromises();

    expect(submitDraft).toHaveBeenCalledTimes(1);
    const submitted = submitDraft.mock.calls[0][0];
    expect(submitted.schemaVersion).toBe(1);
    expect(submitted.system).toBe('coc7');
    expect(submitted.creationMethod).toBe('pointbuy480');
    expect(submitted.profile.name).toBe('周明远');
    expect(submitted.profile.age).toBe(31);
    expect(submitted.coc5Selection).toBeUndefined();
    expect('maxHp' in submitted).toBe(false);
    expect('currentHp' in submitted).toBe(false);
    expect('ownerPlayerId' in submitted).toBe(false);
    expect('roomId' in submitted).toBe(false);
    expect(wrapper.emitted('validated')).toHaveLength(1);
    expect(wrapper.get('[data-testid="validated-summary"]').text()).toContain('周明远');
  });

  it('requests server coc5 candidates and independent luck roll, locks attribute editing, and submits ticket references', async () => {
    const coc5Snapshot = createSampleCoc5Ticket();
    const luckSnapshot: LuckRollTicketSnapshot = {
      ticketId: 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb',
      luck: 75,
      issuedAtUtc: '2026-12-02T12:01:00Z',
      expiresAtUtc: '2026-12-02T12:31:00Z',
    };
    const submitDraft = vi.fn(async (draft: CharacterSheetDraftV1) => ({
      ok: true as const,
      sheet: createMockValidatedSheet(draft),
    }));
    const adapter: CharacterCreationServiceAdapter = {
      rollCoc5: vi.fn().mockResolvedValue(coc5Snapshot),
      rollLuck: vi.fn().mockResolvedValue(luckSnapshot),
      submitDraft,
    };

    const wrapper = mount(Coc7CharacterEditor, { props: { adapter } });

    await wrapper.get('[data-testid="input-name"]').setValue('林墨');
    await wrapper.get('[data-testid="btn-roll-coc5"]').trigger('click');
    await flushPromises();

    expect(adapter.rollCoc5).toHaveBeenCalledTimes(1);
    expect(wrapper.findAll('[data-testid^="coc5-candidate-"]')).toHaveLength(5);

    await wrapper.get('[data-testid="coc5-candidate-2"]').trigger('click');
    expect((wrapper.get('[data-testid="attr-str"]').element as HTMLInputElement).readOnly).toBe(true);
    expect((wrapper.get('[data-testid="attr-str"]').element as HTMLInputElement).value).toBe('65');

    await wrapper.get('[data-testid="btn-roll-luck"]').trigger('click');
    await flushPromises();
    expect((wrapper.get('[data-testid="input-luck"]').element as HTMLInputElement).value).toBe('75');
    expect((wrapper.get('[data-testid="input-luck"]').element as HTMLInputElement).readOnly).toBe(true);

    await wrapper.get('[data-testid="btn-auto-allocate"]').trigger('click');
    await wrapper.get('form').trigger('submit');
    await flushPromises();

    const submitted = submitDraft.mock.calls[0][0];
    expect(submitted.creationMethod).toBe('coc5');
    expect(submitted.attributes.str).toBe(65);
    expect(submitted.luck).toBe(75);
    expect(submitted.coc5Selection).toEqual({
      ticketId: coc5Snapshot.ticketId,
      candidateIndex: 2,
      luckTicketId: luckSnapshot.ticketId,
    });
  });

  it('displays server errors cleanly, escapes untrusted user text without HTML execution, and uses zero client RNG', async () => {
    const xssPayload = '<img src="x" onerror="alert(1)"><b>危险文本</b>';
    const submitDraft = vi.fn()
      .mockResolvedValueOnce({
        ok: false as const,
        errors: [{ code: 'OccupationBudgetMismatch', message: '职业技能点未分配完', field: 'allocations' }],
      })
      .mockImplementationOnce(async (draft: CharacterSheetDraftV1) => ({
        ok: true as const,
        sheet: createMockValidatedSheet(draft),
      }));
    const adapter: CharacterCreationServiceAdapter = {
      rollCoc5: vi.fn(),
      rollLuck: vi.fn(),
      submitDraft,
    };

    const wrapper = mount(Coc7CharacterEditor, { props: { adapter } });
    await wrapper.get('[data-testid="input-name"]').setValue(xssPayload);
    await wrapper.get('[data-testid="input-background"]').setValue(xssPayload);

    await wrapper.get('form').trigger('submit');
    await flushPromises();
    expect(wrapper.get('[data-testid="server-errors"]').text()).toContain('职业技能点未分配完');
    expect(wrapper.emitted('validated')).toBeUndefined();

    await wrapper.get('form').trigger('submit');
    await flushPromises();
    expect(wrapper.findAll('img')).toHaveLength(0);
    expect(wrapper.get('[data-testid="validated-background"]').text()).toBe(xssPayload);

    // Export / Import UI interactions
    await wrapper.get('[data-testid="btn-export-json"]').trigger('click');
    expect(wrapper.emitted('exported')).toHaveLength(1);
    await wrapper.get('[data-testid="textarea-import-json"]').setValue('{"__proto__":{}}');
    await wrapper.get('[data-testid="btn-import-json"]').trigger('click');
    expect(wrapper.get('[data-testid="import-error"]').text()).toContain('危险键名');

    // Static source hygiene check: no client RNG or raw HTML injection in character production files
    const charDir = resolve(process.cwd(), 'src', 'character');
    const prodSources = readdirSync(charDir)
      .filter((file) => (file.endsWith('.ts') || file.endsWith('.vue')) && !file.endsWith('.test.ts'))
      .map((file) => readFileSync(resolve(charDir, file), 'utf8'))
      .join('\n');

    expect(prodSources).not.toContain('Math.random');
    expect(prodSources).not.toContain('getRandomValues');
    expect(prodSources).not.toContain('v-html');
    expect(prodSources).not.toContain('innerHTML');
  });
});

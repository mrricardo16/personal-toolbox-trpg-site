export const CHARACTER_SHEET_SCHEMA_VERSION = 1 as const;
export const CHARACTER_SHEET_SYSTEM = 'coc7' as const;

export type CreationMethod = 'coc5' | 'pointbuy480';

export type Coc7AttributeKey =
  | 'str'
  | 'con'
  | 'siz'
  | 'dex'
  | 'app'
  | 'int'
  | 'pow'
  | 'edu';

export interface Coc7Attributes {
  str: number;
  con: number;
  siz: number;
  dex: number;
  app: number;
  int: number;
  pow: number;
  edu: number;
}

export interface Coc7AttributeDefinition {
  readonly key: Coc7AttributeKey;
  readonly label: string;
  readonly min: number;
  readonly max: number;
}

export type Coc7SkillBase = number | 'half_dex' | 'edu';

export interface Coc7SkillDefinition {
  readonly id: string;
  readonly name: string;
  readonly base: Coc7SkillBase;
  readonly category: string;
  readonly locked?: boolean;
}

export interface Coc7OccupationFormula {
  readonly id: string;
  readonly label: string;
  readonly terms: ReadonlyArray<readonly [Coc7AttributeKey, number]>;
}

export interface Coc7OccupationChoiceGroup {
  readonly label: string;
  readonly choose: number;
  readonly skills: readonly string[];
}

export interface Coc7OccupationDefinition {
  readonly id: string;
  readonly name: string;
  readonly credit: readonly [number, number];
  readonly formulas: readonly Coc7OccupationFormula[];
  readonly fixedSkills: readonly string[];
  readonly choiceGroups: readonly Coc7OccupationChoiceGroup[];
  readonly freeSkills: number;
}

export interface Coc7HouseRules {
  readonly occupationSkillCap: number;
  readonly nonOccupationSkillCap: number;
}

export interface CharacterProfileDraft {
  name: string;
  age: number;
  background: string;
}

export interface SkillAllocationDraft {
  skillId: string;
  occupationPoints: number;
  interestPoints: number;
}

export interface Coc5TicketSelection {
  ticketId: string;
  candidateIndex: number;
  luckTicketId?: string | null;
}

/**
 * Shared CharacterSheetV1 draft payload sent to the server.
 * Deliberately excludes derived HP/SAN, computed skill totals, current HP/SAN, and owner/room identities.
 */
export interface CharacterSheetDraftV1 {
  schemaVersion: 1;
  system: 'coc7';
  profile: CharacterProfileDraft;
  creationMethod: CreationMethod;
  attributes: Coc7Attributes;
  luck: number;
  occupationId: string;
  occupationFormulaId: string;
  occupationChoices: string[];
  allocations: SkillAllocationDraft[];
  coc5Selection?: Coc5TicketSelection | null;
  luckTicketId?: string | null;
}

export interface Coc5CandidateSet {
  readonly index: number;
  readonly attributes: Coc7Attributes;
  readonly luck: number;
  readonly attributeTotal: number;
}

export interface Coc5RollTicketSnapshot {
  readonly ticketId: string;
  readonly issuedAtUtc: string;
  readonly expiresAtUtc: string;
  readonly candidates: readonly Coc5CandidateSet[];
}

export interface LuckRollTicketSnapshot {
  readonly ticketId: string;
  readonly luck: number;
  readonly issuedAtUtc: string;
  readonly expiresAtUtc: string;
}

export interface Coc7InitialDerivedStats {
  readonly initialHp: number;
  readonly maxHp: number;
  readonly initialSan: number;
  readonly maxSan: number;
}

export interface ComputedCoc7Skill {
  readonly skillId: string;
  readonly name: string;
  readonly category: string;
  readonly baseValue: number;
  readonly occupationPoints: number;
  readonly interestPoints: number;
  readonly finalValue: number;
  readonly hardTarget: number;
  readonly extremeTarget: number;
  readonly effectiveCap: number;
  readonly isOccupationSkill: boolean;
  readonly locked: boolean;
}

export interface Coc7SkillPointPools {
  readonly occupationTotal: number;
  readonly occupationSpent: number;
  readonly interestTotal: number;
  readonly interestSpent: number;
  readonly occupationCap: number;
  readonly nonOccupationCap: number;
}

export interface CharacterCreationProvenance {
  readonly creationMethod: CreationMethod;
  readonly validatedAtUtc: string;
  readonly coc5TicketId: string | null;
  readonly coc5CandidateIndex: number | null;
  readonly luckTicketId: string | null;
  readonly importedFromLegacySp: boolean;
}

export interface ValidatedCharacterSheetV1 {
  readonly schemaVersion: 1;
  readonly system: 'coc7';
  readonly roomId: string;
  readonly ownerPlayerId: string;
  readonly profile: CharacterProfileDraft;
  readonly creationMethod: CreationMethod;
  readonly attributes: Coc7Attributes;
  readonly attributeTotal: number;
  readonly luck: number;
  readonly derived: Coc7InitialDerivedStats;
  readonly occupationId: string;
  readonly occupationName: string;
  readonly occupationFormulaId: string;
  readonly occupationFormulaLabel: string;
  readonly creditMin: number;
  readonly creditMax: number;
  readonly occupationChoices: readonly string[];
  readonly occupationSkillIds: readonly string[];
  readonly skills: readonly ComputedCoc7Skill[];
  readonly skillPointPools: Coc7SkillPointPools;
  readonly provenance: CharacterCreationProvenance;
}

export interface CharacterValidationIssue {
  readonly code: string;
  readonly message: string;
  readonly field?: string | null;
}

export type CharacterSubmissionResult =
  | { readonly ok: true; readonly sheet: ValidatedCharacterSheetV1 }
  | { readonly ok: false; readonly errors: readonly CharacterValidationIssue[] };

/**
 * Adapter seam wired by parent integration to server-authoritative character endpoints.
 * Client has zero RNG authority and zero validation authority.
 */
export interface CharacterCreationServiceAdapter {
  rollCoc5(): Promise<Coc5RollTicketSnapshot>;
  rollLuck(): Promise<LuckRollTicketSnapshot>;
  submitDraft(draft: CharacterSheetDraftV1): Promise<CharacterSubmissionResult>;
}

export interface RoomCharacterSheetsSnapshot {
  readonly roomId: string;
  readonly preparedPlayerIds: readonly string[];
  readonly ownSheet: ValidatedCharacterSheetV1 | null;
}

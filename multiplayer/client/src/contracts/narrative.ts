export const MAX_RETAINED_NARRATIVE_ENTRIES = 32;
export const MAX_NARRATIVE_ACTION_BYTES = 1024;

export interface AiNarrativeEntrySnapshot {
  readonly sequence: number;
  readonly requestId: string;
  readonly baseRevision: number;
  readonly narrative: string;
}

export interface AiNarrativeSnapshot {
  readonly roomId: string;
  readonly sequence: number;
  readonly entries: readonly AiNarrativeEntrySnapshot[];
}

export type NarrativeBatchState = 'idle' | 'collecting' | 'generating';

export interface NarrativeBatchSnapshot {
  readonly state: NarrativeBatchState;
  readonly baseRevision: number;
  readonly declarationCount: number;
  readonly hasSubmitted: boolean;
  readonly canSubmit: boolean;
  readonly canGenerate: boolean;
}

export interface NarrativeViewSnapshot {
  readonly roomId: string;
  readonly gameRevision: number;
  readonly history: AiNarrativeSnapshot;
  readonly batch: NarrativeBatchSnapshot;
}

export interface DeclareNarrativeActionRequest {
  expectedGameRevision: number;
  characterId: string;
  actionText: string;
}

export interface GenerateNarrativeRequest {
  expectedGameRevision: number;
}

export interface NarrativeChangedEvent {
  readonly roomId: string;
}

export type NarrativeServerErrorCode =
  | 'narrative_invalid_intent'
  | 'narrative_stale_revision'
  | 'narrative_not_eligible'
  | 'narrative_already_submitted'
  | 'narrative_busy'
  | 'narrative_unavailable'
  | 'narrative_rejected'
  | 'narrative_failed';

export type AiNarrativeSafeStatus =
  | 'idle'
  | 'pending'
  | 'unavailable'
  | 'stale'
  | 'rejected'
  | 'failed';

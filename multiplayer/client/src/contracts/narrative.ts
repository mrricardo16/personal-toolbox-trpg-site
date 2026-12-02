export const MAX_RETAINED_NARRATIVE_ENTRIES = 32;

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

export type AiNarrativeSafeStatus =
  | 'idle'
  | 'pending'
  | 'unavailable'
  | 'stale'
  | 'rejected'
  | 'failed';

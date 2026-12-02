import {
  MAX_RETAINED_NARRATIVE_ENTRIES,
  type AiNarrativeEntrySnapshot,
  type AiNarrativeSnapshot,
  type NarrativeBatchSnapshot,
  type NarrativeViewSnapshot,
} from '../contracts/narrative';

const narrativeTextEncoder = new TextEncoder();

export function measureNarrativeActionBytes(text: string): number {
  return narrativeTextEncoder.encode(text).byteLength;
}

function isNonEmptyTrimmedString(value: unknown): value is string {
  return typeof value === 'string' && value.trim().length > 0 && value.trim() === value;
}

function isValidNarrativeEntry(value: unknown): value is AiNarrativeEntrySnapshot {
  if (typeof value !== 'object' || value === null) {
    return false;
  }

  const candidate = value as Record<string, unknown>;
  return (
    typeof candidate.sequence === 'number'
    && Number.isSafeInteger(candidate.sequence)
    && candidate.sequence >= 1
    && typeof candidate.requestId === 'string'
    && candidate.requestId.trim().length > 0
    && typeof candidate.baseRevision === 'number'
    && Number.isSafeInteger(candidate.baseRevision)
    && candidate.baseRevision >= 1
    && typeof candidate.narrative === 'string'
    && candidate.narrative.trim().length > 0
  );
}

export function isValidNarrativeSnapshot(value: unknown): value is AiNarrativeSnapshot {
  if (typeof value !== 'object' || value === null) {
    return false;
  }

  const candidate = value as Record<string, unknown>;
  if (
    !isNonEmptyTrimmedString(candidate.roomId)
    || typeof candidate.sequence !== 'number'
    || !Number.isSafeInteger(candidate.sequence)
    || candidate.sequence < 0
    || !Array.isArray(candidate.entries)
    || candidate.entries.length > MAX_RETAINED_NARRATIVE_ENTRIES
  ) {
    return false;
  }

  if (candidate.sequence === 0) {
    return candidate.entries.length === 0;
  }

  if (candidate.entries.length === 0) {
    return false;
  }

  let previousSequence = 0;
  const seenRequestIds = new Set<string>();

  for (const entry of candidate.entries) {
    if (!isValidNarrativeEntry(entry)) {
      return false;
    }

    if (entry.sequence <= previousSequence || entry.sequence > candidate.sequence) {
      return false;
    }

    if (seenRequestIds.has(entry.requestId)) {
      return false;
    }

    seenRequestIds.add(entry.requestId);
    previousSequence = entry.sequence;
  }

  const lastEntry = candidate.entries[candidate.entries.length - 1] as AiNarrativeEntrySnapshot;
  return lastEntry.sequence === candidate.sequence;
}

export function areNarrativeSnapshotsEqual(
  left: AiNarrativeSnapshot,
  right: AiNarrativeSnapshot,
): boolean {
  if (
    left.roomId !== right.roomId
    || left.sequence !== right.sequence
    || left.entries.length !== right.entries.length
  ) {
    return false;
  }

  for (let i = 0; i < left.entries.length; i += 1) {
    const a = left.entries[i];
    const b = right.entries[i];
    if (
      a.sequence !== b.sequence
      || a.requestId !== b.requestId
      || a.baseRevision !== b.baseRevision
      || a.narrative !== b.narrative
    ) {
      return false;
    }
  }

  return true;
}

export function shouldAcceptNarrativeSnapshot(
  current: AiNarrativeSnapshot | null,
  next: AiNarrativeSnapshot,
  roomId: string,
): boolean {
  if (!isNonEmptyTrimmedString(roomId) || !isValidNarrativeSnapshot(next)) {
    return false;
  }

  if (next.roomId !== roomId) {
    return false;
  }

  if (current === null) {
    return true;
  }

  if (!isValidNarrativeSnapshot(current) || current.roomId !== roomId) {
    return false;
  }

  if (next.sequence <= current.sequence) {
    // Reject older sequences, reject equal-sequence conflicts, and no-op identical snapshots.
    return false;
  }

  return true;
}

export function isValidNarrativeBatch(value: unknown): value is NarrativeBatchSnapshot {
  if (typeof value !== 'object' || value === null) {
    return false;
  }

  const candidate = value as Record<string, unknown>;
  const validState =
    candidate.state === 'idle'
    || candidate.state === 'collecting'
    || candidate.state === 'generating';

  return (
    validState
    && typeof candidate.baseRevision === 'number'
    && Number.isSafeInteger(candidate.baseRevision)
    && candidate.baseRevision >= 0
    && typeof candidate.declarationCount === 'number'
    && Number.isSafeInteger(candidate.declarationCount)
    && candidate.declarationCount >= 0
    && typeof candidate.hasSubmitted === 'boolean'
    && typeof candidate.canSubmit === 'boolean'
    && typeof candidate.canGenerate === 'boolean'
  );
}

export function isValidNarrativeView(value: unknown): value is NarrativeViewSnapshot {
  if (typeof value !== 'object' || value === null) {
    return false;
  }

  const candidate = value as Record<string, unknown>;
  return (
    isNonEmptyTrimmedString(candidate.roomId)
    && typeof candidate.gameRevision === 'number'
    && Number.isSafeInteger(candidate.gameRevision)
    && candidate.gameRevision >= 1
    && isValidNarrativeSnapshot(candidate.history)
    && candidate.history.roomId === candidate.roomId
    && isValidNarrativeBatch(candidate.batch)
  );
}

export function shouldAcceptNarrativeView(
  current: NarrativeViewSnapshot | null,
  next: NarrativeViewSnapshot,
  roomId: string,
): boolean {
  if (!isNonEmptyTrimmedString(roomId) || !isValidNarrativeView(next)) {
    return false;
  }

  if (next.roomId !== roomId) {
    return false;
  }

  if (current === null) {
    return true;
  }

  if (!isValidNarrativeView(current) || current.roomId !== roomId) {
    return false;
  }

  if (next.gameRevision < current.gameRevision) {
    return false;
  }

  if (next.history.sequence < current.history.sequence) {
    return false;
  }

  if (next.history.sequence === current.history.sequence) {
    return areNarrativeSnapshotsEqual(current.history, next.history);
  }

  return true;
}

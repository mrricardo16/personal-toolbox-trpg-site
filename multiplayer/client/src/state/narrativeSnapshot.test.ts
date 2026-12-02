import { describe, expect, it } from 'vitest';
import {
  MAX_NARRATIVE_ACTION_BYTES,
  MAX_RETAINED_NARRATIVE_ENTRIES,
  type AiNarrativeEntrySnapshot,
  type AiNarrativeSnapshot,
  type NarrativeBatchSnapshot,
  type NarrativeViewSnapshot,
} from '../contracts/narrative';
import {
  areNarrativeSnapshotsEqual,
  isValidNarrativeBatch,
  isValidNarrativeSnapshot,
  isValidNarrativeView,
  measureNarrativeActionBytes,
  shouldAcceptNarrativeSnapshot,
  shouldAcceptNarrativeView,
} from './narrativeSnapshot';

function makeEntry(
  sequence: number,
  overrides: Partial<AiNarrativeEntrySnapshot> = {},
): AiNarrativeEntrySnapshot {
  return {
    sequence,
    requestId: `550e8400-e29b-41d4-a716-${String(sequence).padStart(12, '0')}`,
    baseRevision: 5,
    narrative: `Public narration #${sequence}`,
    ...overrides,
  };
}

function makeSnapshot(
  sequence: number,
  entries: AiNarrativeEntrySnapshot[],
  roomId = 'room-1',
): AiNarrativeSnapshot {
  return { roomId, sequence, entries };
}

describe('narrative snapshot guard', () => {
  it('accepts an initial zero-sequence empty snapshot and strictly newer snapshots for the same room', () => {
    const initialEmpty = makeSnapshot(0, []);
    const first = makeSnapshot(1, [makeEntry(1)]);
    const second = makeSnapshot(2, [makeEntry(1), makeEntry(2)]);

    expect(shouldAcceptNarrativeSnapshot(null, initialEmpty, 'room-1')).toBe(true);
    expect(shouldAcceptNarrativeSnapshot(initialEmpty, first, 'room-1')).toBe(true);
    expect(shouldAcceptNarrativeSnapshot(first, second, 'room-1')).toBe(true);
    expect(shouldAcceptNarrativeSnapshot(null, second, 'room-1')).toBe(true);
  });

  it('rejects wrong-room snapshots and mismatched current-room state', () => {
    const current = makeSnapshot(1, [makeEntry(1)], 'room-1');
    const otherRoomNext = makeSnapshot(2, [makeEntry(1), makeEntry(2)], 'room-2');
    const mismatchedCurrent = makeSnapshot(1, [makeEntry(1)], 'room-2');
    const validNext = makeSnapshot(2, [makeEntry(1), makeEntry(2)], 'room-1');

    expect(shouldAcceptNarrativeSnapshot(null, otherRoomNext, 'room-1')).toBe(false);
    expect(shouldAcceptNarrativeSnapshot(current, otherRoomNext, 'room-1')).toBe(false);
    expect(shouldAcceptNarrativeSnapshot(mismatchedCurrent, validNext, 'room-1')).toBe(false);
    expect(shouldAcceptNarrativeSnapshot(null, validNext, '')).toBe(false);
    expect(shouldAcceptNarrativeSnapshot(null, validNext, '   ')).toBe(false);
  });

  it('rejects older sequences and equal conflicting sequences while no-oping identical snapshots', () => {
    const current = makeSnapshot(2, [makeEntry(1), makeEntry(2)]);
    const older = makeSnapshot(1, [makeEntry(1)]);
    const equalIdentical = makeSnapshot(2, [makeEntry(1), makeEntry(2)]);
    const equalConflictingNarrative = makeSnapshot(2, [
      makeEntry(1),
      makeEntry(2, { narrative: 'Conflicting rewritten narration' }),
    ]);
    const equalConflictingRequestId = makeSnapshot(2, [
      makeEntry(1),
      makeEntry(2, { requestId: '99999999-e29b-41d4-a716-000000000002' }),
    ]);
    const equalConflictingRevision = makeSnapshot(2, [
      makeEntry(1),
      makeEntry(2, { baseRevision: 99 }),
    ]);

    expect(shouldAcceptNarrativeSnapshot(current, older, 'room-1')).toBe(false);
    expect(areNarrativeSnapshotsEqual(current, equalIdentical)).toBe(true);
    expect(shouldAcceptNarrativeSnapshot(current, equalIdentical, 'room-1')).toBe(false);
    expect(areNarrativeSnapshotsEqual(current, equalConflictingNarrative)).toBe(false);
    expect(shouldAcceptNarrativeSnapshot(current, equalConflictingNarrative, 'room-1')).toBe(false);
    expect(shouldAcceptNarrativeSnapshot(current, equalConflictingRequestId, 'room-1')).toBe(false);
    expect(shouldAcceptNarrativeSnapshot(current, equalConflictingRevision, 'room-1')).toBe(false);
  });

  it('accepts bounded evicted snapshots up to 32 entries and validates monotonic ordering and shape', () => {
    const evictedWindowEntries = Array.from(
      { length: MAX_RETAINED_NARRATIVE_ENTRIES },
      (_, index) => makeEntry(index + 9),
    );
    const evictedSnapshot = makeSnapshot(40, evictedWindowEntries);
    expect(isValidNarrativeSnapshot(evictedSnapshot)).toBe(true);
    expect(shouldAcceptNarrativeSnapshot(makeSnapshot(1, [makeEntry(1)]), evictedSnapshot, 'room-1')).toBe(true);

    const malformedCases: unknown[] = [
      null,
      undefined,
      { roomId: '', sequence: 0, entries: [] },
      { roomId: ' room-1 ', sequence: 0, entries: [] },
      { roomId: 'room-1', sequence: -1, entries: [] },
      { roomId: 'room-1', sequence: 1.5, entries: [makeEntry(1)] },
      // sequence 0 cannot have entries
      { roomId: 'room-1', sequence: 0, entries: [makeEntry(1)] },
      // non-zero sequence cannot be empty
      { roomId: 'room-1', sequence: 1, entries: [] },
      // non-monotonic entries
      { roomId: 'room-1', sequence: 2, entries: [makeEntry(2), makeEntry(1)] },
      { roomId: 'room-1', sequence: 2, entries: [makeEntry(2), makeEntry(2, { requestId: 'other-id' })] },
      // tail mismatch with snapshot sequence
      { roomId: 'room-1', sequence: 3, entries: [makeEntry(1), makeEntry(2)] },
      { roomId: 'room-1', sequence: 2, entries: [makeEntry(1), makeEntry(3)] },
      // duplicate requestId in entries
      { roomId: 'room-1', sequence: 2, entries: [makeEntry(1, { requestId: 'dup-id' }), makeEntry(2, { requestId: 'dup-id' })] },
      // invalid entry fields
      { roomId: 'room-1', sequence: 1, entries: [makeEntry(1, { narrative: '   ' })] },
      { roomId: 'room-1', sequence: 1, entries: [makeEntry(1, { baseRevision: 0 })] },
      { roomId: 'room-1', sequence: 1, entries: [makeEntry(1, { requestId: '   ' })] },
      // exceeds bounded 32-entry limit
      {
        roomId: 'room-1',
        sequence: 33,
        entries: Array.from({ length: MAX_RETAINED_NARRATIVE_ENTRIES + 1 }, (_, index) => makeEntry(index + 1)),
      },
    ];

    for (const candidate of malformedCases) {
      expect(isValidNarrativeSnapshot(candidate)).toBe(false);
      expect(shouldAcceptNarrativeSnapshot(null, candidate as AiNarrativeSnapshot, 'room-1')).toBe(false);
    }
  });
});

function makeBatch(overrides: Partial<NarrativeBatchSnapshot> = {}): NarrativeBatchSnapshot {
  return {
    state: 'idle',
    baseRevision: 0,
    declarationCount: 0,
    hasSubmitted: false,
    canSubmit: true,
    canGenerate: false,
    ...overrides,
  };
}

function makeView(
  gameRevision: number,
  sequence: number,
  entries: AiNarrativeEntrySnapshot[],
  batchOverrides: Partial<NarrativeBatchSnapshot> = {},
  roomId = 'room-1',
): NarrativeViewSnapshot {
  return {
    roomId,
    gameRevision,
    history: makeSnapshot(sequence, entries, roomId),
    batch: makeBatch(batchOverrides),
  };
}

describe('narrative view guard and UTF-8 action byte measurement', () => {
  it('measures exact UTF-8 byte lengths for ASCII, multi-byte CJK, and 4-byte emoji', () => {
    expect(MAX_NARRATIVE_ACTION_BYTES).toBe(1024);
    expect(measureNarrativeActionBytes('a'.repeat(1024))).toBe(1024);
    expect(measureNarrativeActionBytes('a'.repeat(1025))).toBe(1025);
    expect(measureNarrativeActionBytes('查'.repeat(341) + 'a')).toBe(1024);
    expect(measureNarrativeActionBytes('查'.repeat(342))).toBe(1026);
    expect(measureNarrativeActionBytes('🔍'.repeat(256))).toBe(1024);
    expect(measureNarrativeActionBytes('🔍'.repeat(256) + 'a')).toBe(1025);
  });

  it('allows same-sequence batch updates while enforcing monotonic gameRevision and history sequence', () => {
    const initial = makeView(3, 1, [makeEntry(1)], {
      state: 'idle',
      baseRevision: 0,
      declarationCount: 0,
      hasSubmitted: false,
      canSubmit: true,
      canGenerate: false,
    });
    const collectingSameSequence = makeView(3, 1, [makeEntry(1)], {
      state: 'collecting',
      baseRevision: 3,
      declarationCount: 1,
      hasSubmitted: true,
      canSubmit: false,
      canGenerate: true,
    });
    const generatingSameSequence = makeView(3, 1, [makeEntry(1)], {
      state: 'generating',
      baseRevision: 3,
      declarationCount: 1,
      hasSubmitted: true,
      canSubmit: false,
      canGenerate: false,
    });
    const nextSequenceSameRev = makeView(3, 2, [makeEntry(1), makeEntry(2)], {
      state: 'idle',
      baseRevision: 0,
      declarationCount: 0,
      hasSubmitted: false,
      canSubmit: true,
      canGenerate: false,
    });
    const higherGameRevSameSequence = makeView(4, 2, [makeEntry(1), makeEntry(2)], {
      state: 'idle',
      baseRevision: 0,
      declarationCount: 0,
      hasSubmitted: false,
      canSubmit: true,
      canGenerate: false,
    });

    expect(shouldAcceptNarrativeView(null, initial, 'room-1')).toBe(true);
    expect(shouldAcceptNarrativeView(initial, collectingSameSequence, 'room-1')).toBe(true);
    expect(shouldAcceptNarrativeView(collectingSameSequence, generatingSameSequence, 'room-1')).toBe(true);
    expect(shouldAcceptNarrativeView(generatingSameSequence, nextSequenceSameRev, 'room-1')).toBe(true);
    expect(shouldAcceptNarrativeView(nextSequenceSameRev, higherGameRevSameSequence, 'room-1')).toBe(true);
  });

  it('rejects lower gameRevision, lower history sequence, equal conflicting history, wrong room, and malformed views', () => {
    const current = makeView(4, 2, [makeEntry(1), makeEntry(2)], {
      state: 'collecting',
      baseRevision: 4,
      declarationCount: 1,
      hasSubmitted: true,
      canSubmit: false,
      canGenerate: true,
    });

    const olderGameRevHigherSeq = makeView(3, 3, [makeEntry(1), makeEntry(2), makeEntry(3)]);
    const higherGameRevOlderSeq = makeView(5, 1, [makeEntry(1)]);
    const equalConflictingText = makeView(4, 2, [
      makeEntry(1),
      makeEntry(2, { narrative: 'Altered text at same sequence' }),
    ]);
    const equalConflictingRequestId = makeView(5, 2, [
      makeEntry(1),
      makeEntry(2, { requestId: '99999999-e29b-41d4-a716-000000000002' }),
    ]);
    const wrongRoom = makeView(5, 3, [makeEntry(1), makeEntry(2), makeEntry(3)], {}, 'room-2');
    const mismatchedHistoryRoom: NarrativeViewSnapshot = {
      ...current,
      history: makeSnapshot(2, [makeEntry(1), makeEntry(2)], 'room-2'),
    };

    expect(shouldAcceptNarrativeView(current, olderGameRevHigherSeq, 'room-1')).toBe(false);
    expect(shouldAcceptNarrativeView(current, higherGameRevOlderSeq, 'room-1')).toBe(false);
    expect(shouldAcceptNarrativeView(current, equalConflictingText, 'room-1')).toBe(false);
    expect(shouldAcceptNarrativeView(current, equalConflictingRequestId, 'room-1')).toBe(false);
    expect(shouldAcceptNarrativeView(current, wrongRoom, 'room-1')).toBe(false);
    expect(isValidNarrativeView(mismatchedHistoryRoom)).toBe(false);
    expect(shouldAcceptNarrativeView(null, mismatchedHistoryRoom, 'room-1')).toBe(false);

    expect(isValidNarrativeBatch({ state: 'unknown', baseRevision: 0, declarationCount: 0, hasSubmitted: false, canSubmit: false, canGenerate: false })).toBe(false);
    expect(isValidNarrativeBatch({ state: 'idle', baseRevision: -1, declarationCount: 0, hasSubmitted: false, canSubmit: false, canGenerate: false })).toBe(false);
    expect(isValidNarrativeBatch({ state: 'idle', baseRevision: 0, declarationCount: -1, hasSubmitted: false, canSubmit: false, canGenerate: false })).toBe(false);
    expect(isValidNarrativeView({ ...current, gameRevision: 0 })).toBe(false);
  });
});

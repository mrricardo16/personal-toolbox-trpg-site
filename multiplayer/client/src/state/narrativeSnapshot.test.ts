import { describe, expect, it } from 'vitest';
import {
  MAX_RETAINED_NARRATIVE_ENTRIES,
  type AiNarrativeEntrySnapshot,
  type AiNarrativeSnapshot,
} from '../contracts/narrative';
import {
  areNarrativeSnapshotsEqual,
  isValidNarrativeSnapshot,
  shouldAcceptNarrativeSnapshot,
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

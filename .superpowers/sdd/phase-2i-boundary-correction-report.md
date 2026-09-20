# Phase 2I Boundary Correction Report

Recorded: 2026-09-20 (Asia/Shanghai).
Review baseline: `eb9b6f4f28ec079ce49a75c7effb3f0a433e8e86`.

## Scope and delivery state

Tasks 1–4 and the existing 2026-09-17 boundary fix are present locally. This resumed session reviewed the existing six-file diff, preserved the production/test changes, updated documentation, and recorded evidence. Tasks 5–10 remain unimplemented. This is not acceptance of a working public automatic NPC continuation feature.

No commit, push, stash, reset, revert, production deployment, or data migration was performed. The original Task 1–4 reports remain unchanged historical evidence. This report and `progress.md` are local-only: `.superpowers/sdd/.gitignore` line 1 (`*`) ignores them; they are not included in the tracked six-file diff.

## Publication authorization follow-up (2026-09-20)

After the review-only session above, the user explicitly requested commit, push, and next-step planning. This report is therefore explicitly included in the correction commit despite the directory ignore rule; `progress.md` and the original Task 1–4 local reports remain unchanged and ignored. The implementation plan now identifies Task 5 as the next execution checkpoint, followed by Tasks 6–10 and their existing gates. No Task 5 production implementation is included. Final commit ID and remote synchronization are verified and reported after delivery, rather than asserted in advance here.

## Corrected boundaries

1. Investigator response capability must be nonempty and every response must be a defined `CombatResponse`. Empty, undefined `99`, and mixed valid/undefined values fail with `NpcCombatContinuationInvariantException` before NPC mutation.
2. Both trusted NPC Begin and Pass independently check room existence and reject a closed room before loading/committing combat state. Missing and closed rooms retain ordinary `RoomNotFound` / `RoomClosed` failures.
3. The pure shared `ValidateActiveStructure` validates nonempty unique order, unique participants, exact order/participant membership, valid current index and active current actor, participant shape, unique investigator-to-character mapping, exactly one matching canonical character row, owner agreement, and investigator responses. NPC loaders invoke it before request actor/target selection. Unknown requested actor IDs in valid state remain ordinary `InvalidParticipant`; a missing canonical current actor is a dedicated invariant. Duplicate character rows no longer escape through `SingleOrDefault` as a generic exception.

Player Begin/Pass keep the default loader branch and existing authority/error order. The private room lock, canonical commit, success-and-Changed publication condition, and same-singleton NPC executor DI are unchanged. No new dice, damage, retry, store refresh, or application publication was introduced.

## Plan-only corrections

- Current valid NPC turns always have a legal opposing investigator: one Begin creates human pending and stops. Direct executor Pass and selector supplied-empty-set coverage retain a lower-layer seam; they do not demonstrate a reachable runtime Pass chain.
- Task 5 must check pending damage first; for active combat it must validate common structure and pending attacker/current/defender/owner/response relations before accepting human or pending STOP. The current shared helper does not implement those pending relations or continuation orchestration.
- Task 5 must validate each Begin result: successful and Changed; exact returned State retained; same RoomId/CombatId; revision input+1; active combat; unchanged round/turn/current attacker; no pending damage; nonempty ExchangeId; exact selected attacker/defender; canonical defender owner/normalized responses; input round/turn/response count; and `CreatedRevision == input.Revision`. A mismatch fails before any second action. An invalid result may not be used to manufacture bound exhaustion.
- Task 6 must add the exact dedicated API catch and safe status-500 `{ "code": "combat_consistency_failure" }` test before Task 7 first calls continuation in production. No revision, exception detail, retry hint, generic catch, or new route. Task 9 regression-tests that existing mapping. This resumed correction did not implement the catch or continuation.

## Changed files

| File | Change |
| --- | --- |
| `multiplayer/server/src/Trpg.Multiplayer.Api/Gameplay/GameCoordinator.cs` | NPC room checks, shared structural validation in NPC loader branches, ordinary unknown Pass actor rejection. |
| `multiplayer/server/src/Trpg.Multiplayer.Api/Gameplay/NpcCombatContinuation.cs` | Extract common active validation; validate response enum values and unique character mapping/rows. |
| `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Gameplay/GameStateTests.cs` | 26 new cases; room store exposed by local fixture. |
| `multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Gameplay/NpcCombatTurnDriverTests.cs` | 5 new pure-validator cases. |
| `docs/superpowers/specs/2026-09-09-npc-attacker-driver-design.md` | Runtime reachability, future stop/postconditions, safe-catch sequencing, accurate implementation status. |
| `docs/superpowers/plans/2026-09-09-npc-attacker-driver-implementation.md` | Task 5–9 requirements and current validation status. |
| `.superpowers/sdd/phase-2i-boundary-correction-report.md` | This local ignored report. |
| `.superpowers/sdd/progress.md` | Append Phase 2I status without replacing Phase 2H history. |

## TDD and current verification evidence

Historical execution on 2026-09-17, carried forward from the previous implementation session by the parent thread:

- New boundary test selection compiled and executed: RED 30 failed / 1 passed / 0 skipped, total 31. The passing case was the already-correct Begin unknown-requested-actor rejection.
- After the boundary fix: GREEN 31 passed / 0 failed / 0 skipped.
- Expanded compatibility selection: GREEN 103 passed / 0 failed / 0 skipped.

The historical RED command text was not recovered in this resumed review. The following filter is reconstructed from the six newly added test method names and selects their 31 theory cases; it is not represented as a recovered historical invocation or a new RED run:

```powershell
dotnet test multiplayer/server/Trpg.Multiplayer.slnx --no-restore --filter 'FullyQualifiedName~GameStateTests.InternalNpcCombat_RejectsMissingOrClosedRoomBeforeMutation|FullyQualifiedName~GameStateTests.InternalNpcCombat_RejectsInvalidDefenderResponsesBeforeMutation|FullyQualifiedName~GameStateTests.InternalNpcCombat_RejectsCorruptCanonicalIdentityBeforeMutation|FullyQualifiedName~GameStateTests.InternalNpcCombat_UnknownRequestedActorRemainsAnOrdinaryRejection|FullyQualifiedName~NpcCombatTurnDriverTests.ValidateNpcTurn_RejectsInvalidDefenderResponses|FullyQualifiedName~NpcCombatTurnDriverTests.ValidateNpcTurn_RejectsDuplicateCharacterIdentityWithDedicatedInvariant' --nologo -v:minimal
```

Case counts respectively: 4 + 6 + 14 + 2 + 3 + 2 = 31. No production rollback was performed to recreate RED.

Current execution on 2026-09-20, independently run and reported by the parent thread during this review:

```powershell
dotnet test multiplayer/server/Trpg.Multiplayer.slnx --no-restore --filter 'FullyQualifiedName~NpcCombatTurnDriverTests|FullyQualifiedName~GameStateTests.InternalNpcCombat|FullyQualifiedName~GameStateTests.InternalCombat_PlayerBegin|FullyQualifiedName~GameStateTests.InternalCombat_PlayerPass|FullyQualifiedName~GameStateTests.InternalCombat_StartAndBegin|FullyQualifiedName~GameStateTests.InternalCombat_Begin|FullyQualifiedName~GameStateTests.InternalCombat_Pass|FullyQualifiedName~PlayerCombatIntentCoordinatorTests|FullyQualifiedName~GameStateTests.CombatDamageGate' --nologo -v:minimal
```

Result: exit 0; 103 passed / 0 failed / 0 skipped; reported test duration 1 second. The resumed reviewer did not redundantly rerun this test command. This selection includes all 31 new cases and existing NPC, player authority, coordinator, and damage-gate compatibility coverage; it is not a full-suite, public-runtime, or visual acceptance claim.

Local review checks: all six tracked changed files and the preexisting progress file decoded with strict UTF-8 and no U+FFFD before edits. Post-edit strict UTF-8/U+FFFD and whitespace checks cover all eight listed files. `git diff --check` covers the tracked diff; ignored report/progress need separate checks. HEAD remains the stated baseline. Parent verification reports no diff in client, GameApi, GameProjection, Single Player `src/`, `build/`, `outputs/`, or fixtures; inspection of the six tracked changed paths and production hunks confirms no CombatDamage logic or DI changes.

## Independent spec compliance and quality review

Conclusion: PASS for the three scoped boundary fixes and the documentation correction. No Critical/Important finding remains in the reviewed six-file diff. This conclusion does not approve Tasks 5–10 as implemented.

- Spec compliance: the fixes reject corrupt NPC canonical input before replacement/publication and preserve ordinary unknown-command failures. Tests assert unchanged stored state/replacement attempts and zero publication; malformed-state and room cases also assert zero dice use.
- Quality: one reusable pure structural validator avoids divergent NPC entry checks. Dedicated invariant exceptions cover duplicate character data. Existing player branching, commit mechanics, and async lock/publication wrappers are preserved.
- Must fix: none within this correction. No unrelated cleanup or speculative refactoring recommended.
- Performance: bounded in-memory validation adds an investigator identity set and at most two captured matching character rows per participant. Character lookup retains the existing per-investigator scan; no new I/O or production performance claim. Larger-roster optimization is outside scope.
- Security/compatibility: no public route, client authority flag, credential, data-schema, or damage-engine change. Current public continuation is absent; installing the safe API exception boundary before enabling it remains a Task 6 prerequisite.
- Change record: production comments retain the actual 2026-09-17 17:52:51 change time, reason, and player-compatibility intent. The 2026-09-20 resumed session updates evidence and documents only. Invalid trusted NPC inputs are intentionally rejected earlier; valid canonical mechanics are preserved.

## Remaining limitations

The focused tests do not establish deployed concurrency, reconnect, delivery, or complete automatic-combat behavior. Task 5 stop/pending/postcondition validation and Task 6 safe-500 handling still require implementation and focused tests before Task 7 wiring. There was no staging/production access and none is required for this local boundary correction; end-to-end acceptance belongs to later authorized tasks. Local rollback, if separately requested, should selectively remove only this correction's reviewed hunks and preserve unrelated work; no rollback was executed.

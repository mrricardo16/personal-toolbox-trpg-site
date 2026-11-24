# Phase 2I A+B Delivery Recovery

Date: 2026-11-24 (Asia/Shanghai). Candidate: delivery/phase-2i-ab, starting HEAD 752d5999fdfee614f95ddc1e0fdefae7e231e903. Phase audit baseline: 639216b3f80384f6889ecac4b2343bf6f7b32f87.

## Delivery status

The original NuGet Value cannot be null (Parameter path1) restore failure did not reproduce in the normal desktop PowerShell environment. dotnet restore multiplayer/server/Trpg.Multiplayer.slnx --nologo passed. No global settings, dependency versions, credentials, source files, or permission settings were changed. This report records the candidate validation and accompanies the cohesive local A+B commit. No push or merge was performed.

## Canonical-side review and scope

The committed baseline spec at 752d599 defines investigator Kind and Side as investigator; that spec and plan contain no OppositionCharacterIds property. The candidate-only internal property and StartCombatCore side reassignment were removed. Combat Start now retains the canonical investigator side, and continuation validation rejects malformed investigator side/shape. The only prior writer was a SignalR test helper; it was removed. The real-time owner-privacy regression now uses a legal NPC-to-investigator pending exchange. The coordinator contract test for forwarding a mocked human defender's exact Begin state remains. A real human-versus-human combat integration case conflicts with the committed same-side rule, so no PvP state or test-only production assignment was retained.

The candidate adds no public Combat Start, encounter, End, Damage, ResolveDamage, or NPC route. The public combat route inventory is exactly:

- POST /api/rooms/{roomId}/game/combat/melee-attack
- POST /api/rooms/{roomId}/game/combat/respond
- POST /api/rooms/{roomId}/game/combat/pass

PlayerCombatIntentCoordinator has exactly three dependencies: IGameCoordinator, IInternalCombatResolutionCoordinator, and ICombatContinuationCoordinator. Continuation has exactly two: the internal NPC executor and NpcCombatTurnDriver. No client files, AI, store/dice/notifier/connection/gate dependency, Host gameplay bypass, or Combat Start change is included. Existing partial commits retain canonical states without rollback/replay; only committed successful transitions invoke continuation, and successful responses use a fresh viewer projection. Disconnect/reconnect remains action-neutral. Historical correction RED evidence was conflicting and remains marked unverified; no historical test is claimed as newly run.

Round-wrap behavior keeps an exact pending damage obligation before ending a defeated side, consumes that disposition, then ends when no pending damage remains. Surviving investigators remain active. Consumed-result readback is idempotent after combat end and does not publish or advance revision on retry; this is covered by current server tests.

## Independent validation

All commands ran in the candidate workspace. No credentialed real API tests were run.

| Gate | Command/evidence | Result |
|---|---|---|
| Restore | dotnet restore multiplayer/server/Trpg.Multiplayer.slnx --nologo | PASS, exit 0 |
| Build | dotnet build multiplayer/server/Trpg.Multiplayer.slnx --no-restore --nologo -v:minimal | PASS, exit 0, 0 warnings / 0 errors |
| Full server suite | dotnet test multiplayer/server/Trpg.Multiplayer.slnx --no-restore --nologo -v:minimal | PASS, 526 passed / 0 failed / 0 skipped |
| Phase 2I focused server suite | plan filter for internal NPC combat, driver, continuation, intent, routes, SignalR, disconnect/reconnect | PASS, 195 passed / 0 failed / 0 skipped |
| Targeted owner/recovery/wrap suite | focused SignalR owner privacy, begin/respond, damage continuation, round-wrap cases | PASS, 10 passed / 0 failed |
| Simultaneous defeat B regression | RED reproduced opposition_defeated for last investigator + last NPC defeat; focused wrap and consumed-readback GREEN | PASS, RED 3 passed / 1 expected failure; GREEN 13/13 |
| Format | dotnet format multiplayer/server/Trpg.Multiplayer.slnx --verify-no-changes --no-restore --verbosity minimal | PASS, exit 0 |
| Client install | npm ci in multiplayer/client | PASS, exit 0; npm reported 12 existing audit vulnerabilities (6 moderate, 6 high); no dependency changes made |
| Client tests/build | npm test -- --run; npm run build | PASS, 39 tests / 6 files; build transformed 50 modules |
| Conformance | approved JSON fixtures | PASS, Check 19, HP 10, Stabilization 21, Combat Opposed 19, Combat Damage 48 |
| Combat Damage exporter | node multiplayer/server/tests/Fixtures/export-combat-damage-conformance.js twice | PASS both; SHA-256 each 0036133BF2BF1F37CBEF7DC7707832C258DE869870B46C17ADCA748FE905CEE7 |
| Single Player offline regression | exact 37-item plan allowlist compared in order to workflow-derived offline list, then executed | PASS, 37/37; sequence identical; credentialed scripts excluded |
| Legacy alias | node build/test-protocol-stability.js separately | PASS, exit 0 |
| JavaScript syntax | node --check for sorted src,build JavaScript files | PASS, 69/69 |
| Formal HTML | two node build/build-single-html.js runs and node build/verify-single-html.js | PASS; LF-normalized SHA before and after each build 0A635D94CDD7284B35433092C834D92BCAD44961C14E30DBD565AB48B7E14D4D; one HTML. Windows CRLF raw SHA restored to pre-build 546585DB8999DA352E79C813C7FF30B8393016A9394FB117A7759BECC0D559C6; Git blob and outputs diff unchanged |
| Scope / text | diff checks from 639216b and 752d599; strict UTF-8 decode and U+FFFD scan | PASS; 20 phase files checked, 20 text files valid, no replacement character |
| Protected paths | client, src, build, outputs, Multiplayer fixtures, .github/workflows | PASS unchanged against both baselines and working tree |

## Source integrity and candidate state

The original source C:\Users\Administrator\.codex\worktrees\595b\personal-toolbox-trpg-site was read-only. At this turn's preflight it remained detached at 752d5999fdfee614f95ddc1e0fdefae7e231e903, with 27 modified and 17 untracked files. SHA-256 was captured for all 44 changed/untracked files before and after validation in ignored candidate-local evidence. Both aggregate manifest hashes are 528600E3EE95AE58D1391C39CE4339C6E9AC9F5E3444D320CFDB35FDDBD96813; every individual file hash matches. Source HEAD and detached status also remained unchanged.

Candidate code/test scope consists of 12 modified files and the new CombatContinuationCoordinatorTests.cs. Two state documents and this report are included. No historical source reports or Start-feature artifacts were copied. The ignored .NET obj and client dependency/build directories are local validation artifacts only. The Combat Damage exporter temporarily emitted LF in its checkout; the original CRLF checkout representation was restored and its Git blob remains identical to baseline.

## Delivery boundary

The final source manifest, scope, diff, and UTF-8 audits passed before the cohesive A+B commit. This report records precommit validation and is included in the local commit. The commit SHA is returned in the delivery response. No push or merge was performed; parent review precedes remote delivery.
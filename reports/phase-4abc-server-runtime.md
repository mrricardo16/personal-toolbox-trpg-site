# Phase 4ABC Server Runtime Acceptance

**Result: PASS** (server runtime and recovery API scope). Baseline: de77a9c plus the two backend changes listed below. No client source, single-player source, dependency manifest/lock, other worktree, or global config was changed. No provider calls, commit, or push.

## Executed gates

- **PASS** Server build: 0 warnings, 0 errors.
- **PASS** Format: dotnet format multiplayer/server/Trpg.Multiplayer.slnx --verify-no-changes --no-restore --verbosity minimal.
- **PASS** git diff --check.
- **PASS** Focused persistence/HTTP tests: 13 passed, 0 failed.
- **PASS** Full server suite: 1106 passed, 0 failed.
- **PASS** Regression red check before fix: create constraint error mapped to AlreadyExists and update constraint error mapped to StaleCheckpointRevision; fixed behavior maps storage failure to StorageUnavailable.

The first test launch hit Windows Event Log permission errors in the sandbox. Passing test commands disabled only that test process logging sink with --environment Logging__EventLog__LogLevel__Default=None:

    dotnet build multiplayer/server/Trpg.Multiplayer.slnx --no-restore --nologo -v:minimal
    dotnet test multiplayer/server/Trpg.Multiplayer.slnx --no-build --no-restore --nologo -v:minimal --environment Logging__EventLog__LogLevel__Default=None
    dotnet test multiplayer/server/Trpg.Multiplayer.slnx --no-build --no-restore --nologo -v:minimal --filter 'FullyQualifiedName~SqliteCampaignCheckpointRepositoryTests|FullyQualifiedName~CampaignCheckpointHttpTests' --environment Logging__EventLog__LogLevel__Default=None
    dotnet format multiplayer/server/Trpg.Multiplayer.slnx --verify-no-changes --no-restore --verbosity minimal

## Live runtime result

**PASS** Three isolated Playwright browser contexts made real HTTP and SignalR calls to an owned Kestrel process. 84 browser evaluations completed with exit code 0. API ran on loopback port 54493; the harness stopped PID 19264 and launched PID 43844 against the same fresh temporary SQLite database.

- Created and joined a room; imported an authored scenario, pinned exact version 1, then imported version 2 without changing the pin; submitted three validated characters.
- Advanced through a private clue and saved before restart. After restart, host then both players recovered with their own proofs and received new sessions. Exact scenario pin, character IDs, progress, and private-clue visibility matched in HTTP, SignalR, and persisted revision payloads.
- **PASS** Old HTTP/SignalR credentials, missing proof, and incorrect proof were rejected. An accepted member proof replay returned 401. Concurrent replay of the accepted host proof returned one 200 and one 401. Duplicate claims with rotated proofs and duplicate restoration were rejected (409); stale revision was rejected.
- **PASS** SQLite trigger fault injection during restore and save returned 503. The current checkpoint hash, revision history, and room availability state rolled back unchanged. After removing the trigger, a retry succeeded.
- **PASS** Continued the recovered scenario to its authored ending; live sync reached all three contexts and final checkpoint revision 5 saved.

A randomized first Spot Hidden attempt did not produce the needed fixture path; the harness closed that room and retried. The final run completed all assertions. Browser visual/control interactions are part of the independent frontend UX lane and were not evaluated here.

## Backend change

- ../multiplayer/server/src/Trpg.Multiplayer.Api/Persistence/SqliteCampaignCheckpointRepository.cs: removed broad SQLite constraint-to-CAS conflict mapping. Explicit transactional CAS checks remain; other constraint failures now use storage error classification.
- ../multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Persistence/SqliteCampaignCheckpointRepositoryTests.cs: added real SQLite create/update history-insert failure coverage, rollback checks, and successful retry after removing the fault trigger.

## Reproduction assets

- phase-4abc-server-runtime/runtime-acceptance-playwright.mjs starts/stops only its own API processes, creates a temporary SQLite DB and random loopback ports, and drives the complete acceptance. It uses the existing multiplayer/client/node_modules/ws package; no dependencies or locks were changed.
- phase-4abc-server-runtime/playwright-driver-template.js is the Playwright browser-tool driver. Replace only its documented port/capability placeholders at execution time; do not store generated capabilities in evidence.
- Run from repo root with current Node, dotnet, Chrome, and the existing Playwright browser tool: node reports/phase-4abc-server-runtime/runtime-acceptance-playwright.mjs <repo-root> <dotnet-exe> chrome --transport=playwright <one-time-capability>. When the harness prints its temporary browser broker port, use that port and the same one-time capability in the driver template, then execute it with the Playwright browser-run-code tool. Record only redacted result lines. The harness cleans up its own API processes, temporary database, and broker.

All proof values, session tokens, invite codes, and one-time driver capabilities are omitted from this report. Both task-owned API processes and the runner were confirmed exited.

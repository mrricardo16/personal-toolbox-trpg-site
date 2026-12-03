# Phase 4B Delivery Report — SQLite Persistence Engine

- **Date**: 2026-12-02
- **Branch**: `delivery/phase-4b-persistence`
- **Baseline**: `b4eb9beabf9104fe072e38d8dccbe63ff52010cb` (`docs/phase-4abc-shared-contract.md`)
- **Validation Status**: **NOT RUN — Parent verification gate pending** (isolated lane with direct file edits only; no package restore, build, test, format, network, MCP, or Git commands executed. No test PASS is claimed.)
- **Product Scope Notice**: Isolated internal persistence engine only; not wired into `Program.cs`, HTTP routes, SignalR hubs, runtime stores, or Vue UI, and not a playable save/resume product until parent integration completes.

---

## 1. Owned Files Modified / Added

### Modified Existing File (sole permitted existing file)
- `multiplayer/server/src/Trpg.Multiplayer.Api/Trpg.Multiplayer.Api.csproj`
  - Added `<PackageReference Include="Microsoft.EntityFrameworkCore.Sqlite" Version="8.0.10" />` only (consistent with `.NET 8.0` and available EF Core 8.0.10 package cache; parent runs package restore).

### New Server Persistence Module (`multiplayer/server/src/Trpg.Multiplayer.Api/Persistence/`)
- `CheckpointProtocol.cs` — Schema/section versions, bounded size/count limits, `CheckpointErrorCode`, allowlisted fixed wire codes and static messages (`CheckpointErrorCodes`), `CheckpointOperationResult<T>`, `CampaignPersistenceOptions`, `EncodedCheckpointPayload`, `SavedCheckpointReceipt`, `LoadedCampaignCheckpoint`, `CampaignCheckpointMetadata`.
- `CheckpointEnvelope.cs` — Versioned immutable server-controlled `CheckpointEnvelope` (`SchemaVersion = 1`), `CheckpointScenarioRef`, and six explicit versioned sections (`RoomMembershipCheckpointSection`, `CanonicalGameCheckpointSection`, `CharacterSheetsCheckpointSection`, `ScenarioProgressCheckpointSection`, `PrivateKnowledgeCheckpointSection`, `PublicNarrationCheckpointSection`) with defensive collection copies and redacted `ToString()` overrides on every record/class.
- `CheckpointValidator.cs` — Deep structural, semantic, bounds, UTC, lowercase SHA-256, player/character distinction, membership/ownership, and unsupported-state validation.
- `CheckpointCodec.cs` — Strict bounded canonical UTF-8 JSON codec built directly on `Utf8JsonWriter` and `Utf8JsonReader` (zero reflection / zero generic object graph serialization), deterministic key ordering, duplicate/unknown field rejection, strict token typing, SHA-256 integrity hashing and constant-time digest verification.
- `CanonicalCheckpointAdapter.cs` — Typed capture/restore adapter between existing canonical runtime types (`RoomSession`, `MultiplayerGameState`, `AiNarrativeHistory`) and `CheckpointEnvelope`, with explicit fail-closed refusal for combat/pending/in-flight/unrepresentable state and strict credential/connection stripping.
- `CampaignPersistenceDbContext.cs` — Internal EF Core SQLite `DbContext` and entity configurations for `persistence_schema_metadata`, `campaign_checkpoints`, and `campaign_checkpoint_revisions`.
- `ICampaignCheckpointRepository.cs` — Server-internal repository boundary (`internal` only; never exposed as an HTTP endpoint).
- `SqliteCampaignCheckpointRepository.cs` — Transactional EF Core SQLite implementation with explicit schema-version initialization/validation (`PRAGMA quick_check(1)`, WAL mode, `PRAGMA foreign_keys = ON`, `PRAGMA synchronous = FULL`, `PRAGMA busy_timeout`), `BEGIN IMMEDIATE` compare-and-swap (`expectedCheckpointRevision == 0` create; exact `+1` update), atomic latest + bounded revision history pruning, column-vs-payload SHA-256 verification, atomic rollback on error, cancellation handling, and zero payload/secret logging.

### New Tests (`multiplayer/server/tests/Trpg.Multiplayer.Api.Tests/Persistence/`)
- `PersistenceTestFixture.cs` — Temporary-directory real SQLite path scope (`TempSqliteDatabaseScope`), log-capturing `ILogger<T>` double, and canonical multi-player sample builders.
- `CheckpointCodecAndAdapterTests.cs` — Lossless capture/encode/decode/restore round-trip, deterministic UTF-8/SHA-256, credential/token/connectionId exclusion, unsupported combat/pending/in-flight/scene/clue fail-closed checks, ownership and player/character collision rejection, strict JSON smuggling/duplicate/type/schema/size rejection, defensive immutability, and redacted `ToString()` verification.
- `SqliteCampaignCheckpointRepositoryTests.cs` — Real temporary-directory SQLite file tests covering create/load/update/bounded pruning, duplicate create (`AlreadyExists`), stale CAS writes (`StaleCheckpointRevision`), non-`+1` rejection, 8-way concurrent create & 8-way concurrent update (exact 1 winner across separate repository instances), independent campaigns & bounded metadata listing, cross-instance reopen (process-restart simulation), pre-commit transactional rollback (`BeforeCommitHook`), corruption detection (payload byte tamper, SHA-256 tamper, metadata column tamper, corrupted SQLite header without fallback), unknown storage schema version / missing table fail-closed (no destructive migration), async cancellation, options validation, and zero payload/secret/path leakage in captured logs.

---

## 2. Exact Internal Persistence APIs

All persistence types live in namespace `Trpg.Multiplayer.Api.Persistence` with `internal` visibility (accessible to parent integration inside `Trpg.Multiplayer.Api` and tests via existing `InternalsVisibleTo`).

### Repository (`ICampaignCheckpointRepository` / `SqliteCampaignCheckpointRepository`)
- `Task<CheckpointOperationResult<bool>> InitializeAsync(CancellationToken cancellationToken = default)`
  - Creates schema v1 tables + `persistence_schema_metadata(id = 1, schema_version = 1)` ONLY when the target SQLite file has zero user tables.
  - On non-empty databases, validates all required tables, required columns, `PRAGMA quick_check(1)`, and exact `schema_version == 1`. Never runs destructive migrations or falls back to an empty database.
- `Task<CheckpointOperationResult<SavedCheckpointReceipt>> SaveAsync(CheckpointEnvelope envelope, long expectedCheckpointRevision, CancellationToken cancellationToken = default)`
  - Validates envelope and encodes canonical UTF-8 + SHA-256 before opening a transaction.
  - Enforces exact `expectedCheckpointRevision == 0` -> `CheckpointRevision == 1` create (`AlreadyExists` + current revision if row exists) and exact `expectedCheckpointRevision >= 1` -> `CheckpointRevision == expected + 1` update (`NotFound` if absent, `StaleCheckpointRevision` + current revision on mismatch).
  - Verifies integrity of existing stored row before updating (fails closed with `DataCorrupted` rather than overwriting corrupted evidence).
  - Atomically commits `campaign_checkpoints` (latest) and `campaign_checkpoint_revisions` (immutable history pruned to `Options.MaxRetainedRevisionsPerCampaign`, default `8`, max `64`) inside a `BEGIN IMMEDIATE` transaction.
- `Task<CheckpointOperationResult<LoadedCampaignCheckpoint>> LoadLatestAsync(Guid campaignId, CancellationToken cancellationToken = default)`
  - Verifies storage schema version, verifies `payload_bytes == payload_utf8.Length`, verifies constant-time SHA-256 digest, strictly decodes + validates `CheckpointEnvelope`, and verifies every indexed SQLite column matches the decoded envelope.
- `Task<CheckpointOperationResult<LoadedCampaignCheckpoint>> LoadRevisionAsync(Guid campaignId, long checkpointRevision, CancellationToken cancellationToken = default)`
  - Loads and integrity-verifies a specific retained revision from `campaign_checkpoint_revisions`.
- `Task<CheckpointOperationResult<IReadOnlyList<CampaignCheckpointMetadata>>> ListCampaignsAsync(int maxCount = 64, CancellationToken cancellationToken = default)`
  - Bounded (`1..256`) metadata-only query (excludes `payload_utf8`, clues, and narration) ordered by `updated_at_utc DESC, campaign_id ASC`.

### Codec & Adapters
- `CheckpointCodec.Encode(CheckpointEnvelope?) -> CheckpointOperationResult<EncodedCheckpointPayload>`
- `CheckpointCodec.Decode(ReadOnlySpan<byte>) -> CheckpointOperationResult<CheckpointEnvelope>`
- `CheckpointCodec.DecodeAndVerify(ReadOnlySpan<byte>, string?) -> CheckpointOperationResult<CheckpointEnvelope>`
- `CheckpointCodec.ComputeSha256Hex(ReadOnlySpan<byte>) -> string`
- `CheckpointValidator.Validate(CheckpointEnvelope?) -> CheckpointErrorCode?`
- `CanonicalCheckpointAdapter.Capture(CanonicalCheckpointCaptureInput?) -> CheckpointOperationResult<CheckpointEnvelope>`
- `CanonicalCheckpointAdapter.Restore(CheckpointEnvelope?, bool allowAdditionalOwnerClues = false) -> CheckpointOperationResult<RestoredCanonicalCampaignState>`

### Fixed Safe Error Codes (`CheckpointErrorCodes`)
- `checkpoint_invalid_request`
- `checkpoint_invalid_envelope`
- `checkpoint_invalid_payload`
- `checkpoint_payload_too_large`
- `checkpoint_unsupported_schema_version`
- `checkpoint_unsupported_combat_state`
- `checkpoint_unsupported_runtime_state`
- `checkpoint_not_found`
- `checkpoint_already_exists`
- `checkpoint_stale_revision`
- `checkpoint_data_corrupted`
- `checkpoint_storage_schema_incompatible`
- `checkpoint_storage_unavailable`
- `checkpoint_operation_cancelled`

### SQLite Schema (`StorageSchemaVersion = 1`)
- `persistence_schema_metadata (id PK CHECK(id=1), schema_version, initialized_at_utc)`
- `campaign_checkpoints (campaign_id PK, room_id, schema_version, checkpoint_revision, game_revision, room_revision, scenario_id, scenario_version, scenario_sha256, created_at_utc, updated_at_utc, payload_utf8 BLOB, payload_sha256, payload_bytes)` + index `ix_campaign_checkpoints_updated_at_utc`
- `campaign_checkpoint_revisions (campaign_id, checkpoint_revision, room_id, schema_version, game_revision, room_revision, created_at_utc, updated_at_utc, payload_utf8 BLOB, payload_sha256, payload_bytes, PK(campaign_id, checkpoint_revision), FK(campaign_id) REFERENCES campaign_checkpoints ON DELETE RESTRICT)`

---

## 3. Representability Matrix

| Canonical Domain / Runtime Field | Persistence Representation | Capture / Restore Policy | Notes |
| :--- | :--- | :--- | :--- |
| Durable `CampaignId` & `CheckpointRevision` | Envelope top-level (`campaignId`, `checkpointRevision`) | Lossless; distinct from transient `RoomId`, `GameRevision`, `RoomRevision` | `CampaignId != RoomId`; increments `+1` on every durable save including narrative-only saves |
| `ScenarioRef` (`scenarioId`, `version`, `contentSha256`) | Envelope optional `scenarioRef` + indexed metadata columns | Lossless validated record | Matches Phase 4A wire shape; `null` for legacy built-in 2-scene demo |
| `RoomSession` (`RoomId`, `HostPlayerId`, `MaxPlayers`, `Status`, `Revision`, `CreatedAt`, `Players` ID/Nickname/IsHost/IsReady) | `RoomMembershipCheckpointSection` (`sectionVersion = 1`) | Lossless | Exact membership & unique host invariant enforced |
| `RoomPlayer.IsConnected` | Intentionally excluded | Always restored as `false` | Transient SignalR connection-registry state; members reconnect via parent resume flow |
| `RoomSession.AiConfiguration` (`Provider`, `Endpoint`, `Model`) | `RoomAiConfigurationCheckpointRecord` | Lossless for non-secret metadata; HTTPS-only with no URL userinfo | `CredentialPresent` is NEVER persisted and always restores as `false` |
| `IRoomCredentialStore` API keys, `PlayerSessionToken`, `InviteCode`, SignalR `ConnectionId` | Strictly forbidden / absent from schema | Never accepted, persisted, logged, or restored | Host re-enters API credential after restart; parent issues fresh session tokens on authenticated resume |
| `MultiplayerGameState` (`RoomId`, `Revision`, `Status`, `CreatedAt`) | `CanonicalGameCheckpointSection` (`sectionVersion = 1`) | Lossless | Exact `RoomId` and `GameRevision` consistency enforced |
| `CharacterState` (`CharacterId`, `OwnerPlayerId`, `Name`, `CheckValues`, `CombatLoadout`) | `CanonicalCharacterCheckpointRecord` | Lossless (`melee_non_impaling` weapons + `FixedArmor`) | Enforces `CharacterId != OwnerPlayerId`, `CharacterId` disjoint from all `PlayerId`, and `OwnerPlayerId` in `RoomMembership.Players` |
| `CharacterHealthState` (`CurrentHp`, `MaxHp`, `Con`, `MajorWound`, `Unconscious`, `DyingEpisode` + `Checks`, `Stabilized`, `DeadCondition`, `TreatmentHistory`, `History`, `LastDamageEvent`) | `CharacterHealthCheckpointRecord` | 100% lossless (all 11 canonical fields & sub-records) | Preserves bounded limits (`80` damage / `60` treatment / `40` dying checks) and dead/dying/stabilized mutual-exclusion invariants |
| `GameCheckRecord` (`LastCheck`) | `GameCheckCheckpointRecord` | Lossless | Enforces check `PlayerId`/`CharacterId` ownership consistency |
| `InvestigationState` (`SceneId`, ordered `Attempts`, `GameCheckRecord`, `DiscoveredClueRecord`) | `ScenarioProgressCheckpointSection.CurrentSceneId` + `PrivateKnowledgeCheckpointSection.InvestigationAttempts` | Lossless in legacy adapter for built-in scenes/actions | Preserves exact per-player ownership, commit order, and `SourceCheckId == Check.CheckId` |
| `AiNarrativeHistory` (`RoomId`, `Sequence`, bounded `Entries` up to 32) | `PublicNarrationCheckpointSection` (`sectionVersion = 1`) | Lossless (including evicted sequence boundaries via `CreateAtSequenceBoundary` + `TryAppend`) | Plain presentation text only; no raw model response or provider diagnostics |
| `CharacterSheetV1` (`schemaVersion = 1`, `system = coc7`, profile, creationMethod, attributes, luck, `initialHp`, `initialSan`, occupation, choices, allocations, computedSkills, pools, provenance) | `CharacterSheetsCheckpointSection` (`sectionVersion = 1`) | Validated & persisted losslessly in codec/repository | Ready for Phase 4C mapping; distinct from runtime `CharacterHealthState.CurrentHp` |
| Scenario progress (`CurrentSceneId`, `VisitedSceneIds`, `CompletedSceneIds`, `Flags`, `Tension`, `Progress`, `EndingId`) & `AdditionalOwnerClues` | `ScenarioProgressCheckpointSection` + `PrivateKnowledgeCheckpointSection.AdditionalOwnerClues` | Validated & persisted losslessly in codec/repository | Legacy `CanonicalCheckpointAdapter.Restore` fails closed (`checkpoint_unsupported_runtime_state`) on unrecognized non-demo scenes or `AdditionalOwnerClues` unless parent provides the Phase 4A runtime target |
| `MultiplayerGameState.Combat` (`CombatSession` — active combat, pending exchange, pending damage disposition, or ended combat session) | `CombatStateKind = "none"` only | **FAIL CLOSED (`checkpoint_unsupported_combat_state`)** on capture, decode, and restore | Zero silent loss of combat state or in-memory `CombatStartOperationStore` leases/continuations |
| Non-`melee_non_impaling` `CombatWeaponProfile.Mode` | Rejected | **FAIL CLOSED (`checkpoint_unsupported_combat_state`)** | Prevents silent downgrade of future firearms/impaling weapons |
| In-flight AI narrative generation or pending player narrative declarations | Rejected via explicit capture flags (`HasInFlightAiOperation`, `HasPendingNarrativeDeclarations`) | **FAIL CLOSED (`checkpoint_unsupported_runtime_state`)** | In-flight provider work is never persisted or auto-resumed |

---

## 4. Mandatory Parent Integration Rules & Pending Work

> **IMPORTANT**: Parent integration **MUST refuse save and restore** whenever `CanonicalCheckpointAdapter` returns `checkpoint_unsupported_combat_state` or `checkpoint_unsupported_runtime_state` (including active combat, pending exchanges, pending damage dispositions, ended combat sessions, in-flight AI operations, or pending narrative declarations) until full persistence support for those states is explicitly implemented and tested. Never strip `Combat` or ignore adapter refusal to force a save.

Remaining parent-owned work before Phase 4 persistence is live:
1. **Package Restore & Verification Gate**:
   - Run in `multiplayer/server`:
     ```powershell
     dotnet restore Trpg.Multiplayer.slnx --nologo
     dotnet build Trpg.Multiplayer.slnx --no-restore --nologo -v:minimal
     dotnet test Trpg.Multiplayer.slnx --no-restore --filter "FullyQualifiedName~Persistence" --nologo -v:minimal
     dotnet test Trpg.Multiplayer.slnx --no-restore --nologo -v:minimal
     dotnet format Trpg.Multiplayer.slnx --verify-no-changes --no-restore --verbosity minimal
     ```
2. **DI & Startup Wiring (`Program.cs`)**:
   - Inject configured local SQLite path into `CampaignPersistenceOptions`, register `ICampaignCheckpointRepository` (`SqliteCampaignCheckpointRepository`), and call `InitializeAsync` at startup (failing startup closed on `DataCorrupted` or `StorageSchemaIncompatible` — never deleting or recreating the database).
3. **Gate-Serialized Save Orchestration**:
   - Capture `RoomSession`, `MultiplayerGameState`, `AiNarrativeHistory`, and Phase 4A/4C state strictly under `RoomMutationDeliveryGate` after confirming no in-flight AI operation or pending declarations exist, then persist via `ICampaignCheckpointRepository.SaveAsync` with tracked `expectedCheckpointRevision`.
4. **Cross-Lane Adapters (4A Scenario & 4C Character)**:
   - Map Phase 4A `ScenarioRef`, authored scene graph progress, flags, and owner clues to/from `ScenarioProgressCheckpointSection` and `PrivateKnowledgeCheckpointSection.AdditionalOwnerClues`.
   - Map Phase 4C validated `CharacterSheetV1` records to/from `CharacterSheetsCheckpointSection` (preserving distinct initial vs runtime HP/SAN).
5. **Authenticated Resume Flow**:
   - Implement an explicit authenticated campaign-resume endpoint/flow under `RoomMutationDeliveryGate` that restores all canonical stores all-or-nothing, issues **fresh** CSPRNG `PlayerSessionToken`s and invite codes (never restoring old bearer tokens, never inventing membership, never resuming provider work), keeps `IsConnected = false` until SignalR `AttachSession`, and allows Host re-entry of AI provider API credentials (`CredentialPresent` starts `false`).
   - Never expose raw `CheckpointEnvelope` JSON or `ICampaignCheckpointRepository` directly on any HTTP endpoint.

## Parent isolated delivery verification

Parent review: examined transactional CAS, canonical capture/restore and credential exclusion boundaries. Actual EF Core SQLite restore/build/format and 1034/1034 tests PASS. Active or ended combat objects and pending AI/declarations are explicitly unsupported by current capture. New scenario definitions and full custom scenario progression still require durable integration adapters; never restore old bearer/invite tokens. No HTTP endpoint or live persistence wired.

Evidence: %LOCALAPPDATA%/trpg-phase4b-persistence-runs/20261202-154950-implement.jsonl.tests.txt. Original worker did not execute tests; parent gate supersedes pending status. Original 595b manifest and protected paths unchanged. No integrated product or real provider acceptance claimed.

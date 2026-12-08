# Phase 6A Browser Regression & PostgreSQL Migration / Backup-Restore Acceptance Harness

Standalone, reproducible browser acceptance harness for **Phase 6A PostgreSQL persistence, lossless SQLite → PostgreSQL CLI migration, and `pg_dump` / `pg_restore` disaster-recovery verification** (`delivery/phase-6a-postgresql`).

## Scope & Safety Invariants

- Lives strictly under `multiplayer/browser-tests/phase6a/`; does **not** modify production server/client code, Phase 5C harness files, lockfiles, or `E:/automated-testing/`.
- Reuses `multiplayer/browser-tests/phase5c/lib/runtime.mjs` and the Phase 5C disposable isolated deterministic AI gateway (`Phase5CDeterministicFixtureGateway`, zero outbound LLM requests) without modifying Phase 5C.
- **Protects existing local PostgreSQL service (port 5432)**: fail-closed rejects port `5432`, non-loopback hosts, system databases (`postgres`, `template0`, `template1`), identical primary/restore databases, and `public` / `pg_*` / `information_schema` schemas.
- **Zero credential leakage**: PostgreSQL connection strings are accepted **only** via environment variables, never via CLI arguments; `psql`/`pg_dump`/`pg_restore` receive credentials solely via `PG*` environment variables; passwords, connection strings, recovery proofs, session tokens, synthetic AI keys, and private background sentinels are redacted from stdout/logs and verified absent from `summary.json`.
- **No false pass or skip**: missing environment variables, unavailable disposable PostgreSQL databases, missing PG 18 client tools, or build failures terminate with a non-zero exit code.
- **`pgvector` out of scope**: installing/enabling `pgvector` is a separate infrastructure task and is intentionally not part of this harness.

## Prerequisites

- Node.js with existing `multiplayer/client/node_modules` installed
- .NET 8 SDK (`dotnet`) with pre-built `multiplayer/server` binaries / local NuGet cache (`Npgsql 8.0.9`, `Npgsql.EntityFrameworkCore.PostgreSQL 8.0.0`, `Microsoft.EntityFrameworkCore.Sqlite 8.0.10`)
- External Playwright module: `E:/automated-testing/node_modules/playwright`
- Chrome executable: `C:/Program Files/Google/Chrome/Application/chrome.exe`
- PostgreSQL 18 client tools (`psql.exe`, `pg_dump.exe`, `pg_restore.exe`): `C:/Program Files/PostgreSQL/18/bin`
- **Two isolated fresh disposable test databases** provisioned by the parent/operator on a disposable loopback PostgreSQL instance on a non-5432 port (e.g., `127.0.0.1:55432`, databases `trpg_p6a_primary` and `trpg_p6a_restore`).

## Environment Variables

| Variable | Required | Description |
| :--- | :--- | :--- |
| `TRPG_PHASE6A_PG_PRIMARY_CONNECTION_STRING` | Yes | Single-line Npgsql connection string to the **first** disposable loopback test DB (explicit non-5432 `Port`, non-system `Database`). |
| `TRPG_PHASE6A_PG_RESTORE_CONNECTION_STRING` | Yes | Single-line Npgsql connection string to the **second** isolated fresh loopback test DB (explicit non-5432 `Port`, distinct from Primary DB). |
| `TRPG_PHASE6A_PG_SCHEMA` | No | Dedicated non-public schema name (`^[a-z_][a-z0-9_]{0,62}$`). Defaults to an auto-generated `trpg_p6a_<yyyymmdd>_<hhmmss>_<rand4>` schema (automatically cleaned up on exit unless `--keep-temp` is passed). |
| `TRPG_PHASE6A_PG_BIN_DIR` | No | PostgreSQL client tools directory (default: `C:/Program Files/PostgreSQL/18/bin`). |
| `PLAYWRIGHT_PATH` | No | External Playwright module path (default: `E:/automated-testing/node_modules/playwright`). |
| `CHROME_PATH` | No | Chrome executable path (default: `C:/Program Files/Google/Chrome/Application/chrome.exe`). |

## Exact Invocation Commands (run from repository root)

### 1. Full Phase 6A Browser Regression + Migration + Backup/Restore Acceptance

```powershell
$env:TRPG_PHASE6A_PG_PRIMARY_CONNECTION_STRING = "Host=127.0.0.1;Port=<isolated_port>;Database=<primary_test_db>;Username=<test_user>;Password=<test_pass>"
$env:TRPG_PHASE6A_PG_RESTORE_CONNECTION_STRING = "Host=127.0.0.1;Port=<isolated_port>;Database=<restore_test_db>;Username=<test_user>;Password=<test_pass>"

node multiplayer/browser-tests/phase6a/run-phase6a-acceptance.mjs `
  --playwright-path "E:/automated-testing/node_modules/playwright" `
  --chrome-path "C:/Program Files/Google/Chrome/Application/chrome.exe" `
  --pg-bin-dir "C:/Program Files/PostgreSQL/18/bin"

Remove-Item Env:TRPG_PHASE6A_PG_PRIMARY_CONNECTION_STRING -ErrorAction SilentlyContinue
Remove-Item Env:TRPG_PHASE6A_PG_RESTORE_CONNECTION_STRING -ErrorAction SilentlyContinue
```

### 2. Standalone PostgreSQL Backup/Restore Verifier (`pg_dump` + `pg_restore` + Negative Cases)

Can also be executed independently against an already-populated Primary DB dedicated schema and an empty Restore DB:

```powershell
$env:TRPG_PHASE6A_PG_PRIMARY_CONNECTION_STRING = "Host=127.0.0.1;Port=<isolated_port>;Database=<primary_test_db>;Username=<test_user>;Password=<test_pass>"
$env:TRPG_PHASE6A_PG_RESTORE_CONNECTION_STRING = "Host=127.0.0.1;Port=<isolated_port>;Database=<restore_test_db>;Username=<test_user>;Password=<test_pass>"

node multiplayer/browser-tests/phase6a/verify-pg-backup-restore.mjs `
  --schema "<dedicated_schema>" `
  --pg-bin-dir "C:/Program Files/PostgreSQL/18/bin"

Remove-Item Env:TRPG_PHASE6A_PG_PRIMARY_CONNECTION_STRING -ErrorAction SilentlyContinue
Remove-Item Env:TRPG_PHASE6A_PG_RESTORE_CONNECTION_STRING -ErrorAction SilentlyContinue
```

### Optional Flags

- `--out-dir "<path>"`: directory for sanitized `summary.json` and safe screenshots (default: `%LOCALAPPDATA%/trpg-phase6a-runs/<timestamp>`).
- `--schema "<name>"`: explicit dedicated non-public schema name (caller-supplied schemas are not auto-dropped on exit).
- `--fixture-delay-ms <0..10000>`: synthetic AI completion delay in ms (default: `400`).
- `--headed`: show Chrome windows during execution.
- `--keep-temp`: preserve temporary SQLite files, dump archives, isolated server copy, and harness-generated schemas for inspection.

## Test IDs Covered

| Test ID | Type | Verification Summary |
| :--- | :--- | :--- |
| `p6a-00-preflight-and-build` | Positive | Validates non-5432 loopback Primary & Restore PG DBs, PG 18 client tools, Chrome/Playwright, clean dedicated schema, `public` baseline, and builds isolated deterministic AI fixture server outside repo. |
| `p6a-01-sqlite-setup-and-pin` | Positive | 3 isolated Chrome contexts (Host/Alice/Bob) create/join, sync live roster, verify non-host readonly scenario authority, pin `clocktower-bell-case` v1 with zero DOM secrets, ready up, submit valid CoC 7e sheets, and initialize game on SQLite. |
| `p6a-02-sqlite-private-clues-and-ai` | Positive | Discovers actual server-side private clues with strict owner-only isolation (Bob holds 0 clues), runs deterministic AI Round 1 (`tower-foyer`) and Round 2 (`telegraph-room`), verifies privacy & gateway audit. |
| `p6a-03-sqlite-checkpoint-and-offline-backup` | Positive | Saves multi-revision SQLite checkpoints (rev 1 & 2), stops SQLite Kestrel cleanly, verifies zero `-wal`/`-shm`/`-journal` sidecars, copies verified offline backup, and records SHA-256. |
| `p6a-04-cli-neg-credentials-and-unsafe-schema` | Negative | Real production `migrate-checkpoints` CLI rejects CLI credential args without echoing secret (exit 2), rejects `public` schema (exit 2), and rejects mixed SQLite/PG config (exit 2). |
| `p6a-05-cli-neg-sidecar-and-corrupted-source` | Negative | Real production `migrate-checkpoints` CLI rejects SQLite copy with `-wal` sidecar (`migration_source_not_offline_backup`, exit 1) and corrupted backup (`migration_source_corrupted`, exit 1) with 0 target writes. |
| `p6a-06-cli-dry-run-apply-verify` | Positive | Real production `migrate-checkpoints` `--dry-run` (0 writes), `--apply` (atomic commit + independent read-back verification), and `--verify-only` pass with matching manifest SHA-256, unchanged backup file, and secret-free output. |
| `p6a-07-cli-neg-target-not-empty` | Negative | Re-running `--apply` against populated target schema fails closed (`migration_target_not_empty`, exit 1) without deleting or altering migrated rows. |
| `p6a-08-pg-neg-invalid-and-order-recovery` | Negative | After cutover to Primary PG, UI rejects member recovery before Host (`checkpoint_host_must_resume`) and rejects invalid Host proof (`checkpoint_recovery_proof_rejected`), clearing proof input. |
| `p6a-09-pg-resume-and-isolation` | Positive + Negative | Host/Alice/Bob recover via UI with original SQLite proofs, rotate proofs (old proof replay rejected), omit stored AI credentials (`未配置`), preserve scene (`一楼电报室`), 2-entry narrative history, and owner-only private clue isolation. |
| `p6a-10-pg-continue-round3-and-checkpoint` | Positive | Host re-saves synthetic key, Round 3 advances to `序号 3` feeding restored `[1, 2]` history into AI context, refreshes and saves new checkpoint (rev 6) verified directly in Primary PG. |
| `p6a-11-pg-dump-restore-verify` | Positive | Real `pg_dump` (custom format, dedicated schema only) and `pg_restore` (`--exit-on-error --single-transaction`) into second isolated Restore DB preserve exact 3 tables, `schema_version = 1`, row counts, and SHA-256 digests with `public` untouched. |
| `p6a-12-pg-restore-neg-cases` | Negative | `pg_restore` fails closed on corrupted dump archive and on re-restoring into an already-populated schema while preserving existing restored rows and `public` intact. |
| `p6a-13-restored-pg-resume-and-continue` | Positive + Negative | Kestrel starts against Restore DB: rejects pre-migration Host proof, recovers all 3 players via UI with rotated PG proofs (rotating again), preserves scene/3-entry history/private clues/omitted key, runs Round 4 (`[1, 2, 3]` history), saves rev 10 while Primary DB stays isolated at rev 6. |
| `p6a-14-final-privacy-close-and-no-pageerrors` | Positive | Final DOM/API privacy audit across all 3 browsers, all gateway audit records leak-free, `public` schemas untouched in both DBs, clean room closure, and zero uncaught `pageerror`. |

## Output Artifacts

- `<out-dir>/summary.json`: sanitized machine-readable acceptance report containing status, assertion records, schema name, non-secret counts/revisions, manifest/backup/dump SHA-256 hashes, and zero credentials/proofs/private text.
- `<out-dir>/screenshots/p6a-01-pg-round3-checkpoint.png` and `p6a-02-restored-pg-round4.png`: captured only after `captureSafeScreenshot` verifies zero recovery proof cards or credential inputs are visible/populated.

# Phase 6A browser and backup/restore acceptance

Baseline: 17fa71f. Independent DC gate PID 42156, exit 0, runtime 84.02s. Finished UTC: 2026-12-08T04:13:50.600Z
- All 15 browser assertions passed; zero uncaught page errors.
- Real Chrome / Playwright, Kestrel / Vite, SQLite and two isolated PostgreSQL 18.4 databases.
- SQLite checkpoint rev 2 migrated via actual CLI dry-run/apply/verify; source unchanged. Three original recovery proofs worked, rotated and rejected on replay; private clue isolation preserved.
- Round 3 on primary PG saved rev 6; pg_dump/pg_restore digests matched, corrupt/duplicate restore rejected; restored PG Round 4 saved rev 10 while primary remained rev 6.
- Both public schemas unchanged; no stored API credentials; deterministic test-only AI gateway, no external provider.
- Initial attempt blocked by missing client node_modules; npm ci and client build passed before rerun. Existing glob deprecation warning noted.
- Temporary test cluster stopped and cleaned, existing service Running.

Assertion IDs:
- PASS p6a-00-preflight-and-build
- PASS p6a-01-sqlite-setup-and-pin
- PASS p6a-02-sqlite-private-clues-and-ai
- PASS p6a-03-sqlite-checkpoint-and-offline-backup
- PASS p6a-04-cli-neg-credentials-and-unsafe-schema
- PASS p6a-05-cli-neg-sidecar-and-corrupted-source
- PASS p6a-06-cli-dry-run-apply-verify
- PASS p6a-07-cli-neg-target-not-empty
- PASS p6a-08-pg-neg-invalid-and-order-recovery
- PASS p6a-09-pg-resume-and-isolation
- PASS p6a-10-pg-continue-round3-and-checkpoint
- PASS p6a-11-pg-dump-restore-verify
- PASS p6a-12-pg-restore-neg-cases
- PASS p6a-13-restored-pg-resume-and-continue
- PASS p6a-14-final-privacy-close-and-no-pageerrors

Remaining: pgvector extension and compatible client dependency validation; final roadmap reconciliation and formal delivery. No actual live campaign migrated.

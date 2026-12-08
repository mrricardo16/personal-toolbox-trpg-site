# Phase 6A SQLite to PostgreSQL migration acceptance

Baseline: 207cb91. Independent DC gate completed 2026-12-08, PID 50536, exit 0, runtime 118.36s.
- Build and format PASS.
- Offline full suite: 1132 passed, 0 failed, 17 real PostgreSQL tests skipped.
- PostgreSQL 18.4 isolated SCRAM-authenticated instance: persistence suite 62 passed, 0 failed, 0 skipped, including all 17 real PostgreSQL tests.
- Unique total: 1149 passed; persistence suite overlaps offline tests.
- Migration exercised multi-campaign exact history, byte and metadata preservation, source immutability, dry-run, verify-only, nonempty target and concurrent writer refusal, atomic rollback, schema isolation, pinned scenario/private clues and original recovery proof after PostgreSQL restart.
- First offline failure corrected by valid canonical test fixture revision numbers, no production validation weakened.
- Temporary instance stopped and cleaned; existing service Running.

Scope: tested synthetic offline backups only; no existing live campaign migrated. pgvector installation, backup/restore drill and browser regression pending. CLI uses --dry-run, --apply, --verify-only. No external AI provider invoked.

# Phase 6A-1 PostgreSQL compatibility acceptance

Baseline: de9fad9. Independent DC gate completed 2026-12-08, PID 32952, exit 0.
- Build: zero warnings/errors; format PASS.
- Offline suite: 1125 passed, 0 failed, 10 real PostgreSQL tests skipped.
- PostgreSQL 18.4 isolated SCRAM-authenticated instance: persistence suite 48 passed, 0 failed, 0 skipped, including all 10 real PostgreSQL tests.
- Unique total: 1135 passed (do not add overlapping persistence tests).
- Real database exercised initialization, CAS concurrency, rollback, integrity, isolation, configuration and HTTP checkpoint restart/resume.
- Earlier failures: C#12 compatibility and Npgsql advisory corrected; early host configuration fixed in shared test factory. Npgsql 8.0.9 restored with NU1903 treated as error.
- Temporary database shut down and cleaned; existing PostgreSQL service Running.

Scope: compatibility slice only. SQLite retained, pgvector installation and actual migration tool, import verification, backup/restore and browser-level PostgreSQL regression remain pending. No actual existing campaign database migrated. No external AI provider invoked.

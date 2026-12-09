# Phase 6A pgvector compatibility acceptance

Baseline: 82eef76. Independent DC gate completed 2026-12-09, PID 49080, exit 0, runtime 152.95s.
- Native pgvector 1.0.0 official source commit 5ffa949c3f286ec8fe3b37ec4c17dd24d2522afc built with MSVC x64 and Windows SDK 10.0.26100 for PostgreSQL 18.4.
- Installed vector.dll SHA-256: F925BD887A3A879E18D59DBE97B816E6922E1888C00C93EEA248A45E4AF8ECD2.
- Isolated database CREATE EXTENSION vector succeeded; extversion 1.0.0; identical-vector cosine distance 0.
- Restore/build/format PASS; offline suite: 1146 passed, 0 failed, 21 real database tests skipped.
- Isolated persistence suite: 80 passed, 0 failed, 0 skipped (includes all 21 real database tests). Unique backend total: 1167 passed.
- 18 new vector probe cases: 14 connection guard cases and 4 real vector cases (4/1024-dimension roundtrip, exact cosine ranking, EF Core mapping/SQL translation, HNSW index/query).
- Test-only Pgvector 0.3.2 / Pgvector.EntityFrameworkCore 0.2.2; production dependencies unchanged.
- Separate client gate PID 11408: 177/177 Vitest tests passed, production build passed, exit 0.
- Browser acceptance previously 15/15, see phase-6a-browser-backup-acceptance.md.
- Temporary test cluster stopped and cleaned; existing PostgreSQL service Running.

No actual live campaign migration; no external AI call, RAG tables or embedding model selection. README and roadmap synchronization remains before formal delivery.

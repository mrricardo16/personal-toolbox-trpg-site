#!/usr/bin/env node
import fs from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import {
  AssertionRecorder,
  createTempWorkDir,
  makeTimestamp,
  safeRemoveDir,
} from '../phase5c/lib/runtime.mjs';
import {
  DEFAULT_PG_BIN_DIR,
  ENV_PG_BIN_DIR,
  ENV_PG_PRIMARY_CONN,
  ENV_PG_RESTORE_CONN,
  ENV_PG_SCHEMA,
  Phase6ARedactor,
  REQUIRED_CHECKPOINT_TABLES,
  computeSchemaDigest,
  inspectPgCheckpointSchema,
  isValidDedicatedSchemaName,
  listSchemaTables,
  parseNpgsqlConnectionString,
  registerPgSecrets,
  resolvePgClientTools,
  runPgDump,
  runPgRestore,
  schemaExists,
  sha256File,
  validateIsolatedPgTargets,
} from './lib/pg-tools.mjs';

function sameOrderedList(a, b) {
  return Array.isArray(a) && Array.isArray(b) && a.length === b.length && a.every((v, idx) => v === b[idx]);
}

/**
 * Executes real pg_dump -> pg_restore -> parity verification and negative restore cases
 * between two isolated disposable PostgreSQL databases on a dedicated non-public schema.
 */
export function runPgBackupRestoreVerification({
  tools,
  primaryTarget,
  restoreTarget,
  schema,
  workDir,
  recorder,
  redactor,
  lane = 'phase6a',
  primaryPublicBefore = null,
  restorePublicBefore = null,
}) {
  if (!isValidDedicatedSchemaName(schema)) {
    throw new Error(`Unsafe schema "${schema}" rejected for backup/restore verification.`);
  }

  fs.mkdirSync(workDir, { recursive: true });
  const primaryPubBaseline = primaryPublicBefore ?? listSchemaTables(tools, primaryTarget, 'public', redactor);
  const restorePubBaseline = restorePublicBefore ?? listSchemaTables(tools, restoreTarget, 'public', redactor);

  const primaryBefore = inspectPgCheckpointSchema(tools, primaryTarget, schema, redactor);
  const primaryTablesExact = sameOrderedList(primaryBefore.tables, REQUIRED_CHECKPOINT_TABLES);
  if (!primaryBefore.exists || !primaryTablesExact || primaryBefore.schemaVersion !== 1 || primaryBefore.latestRows.length === 0) {
    throw new Error(
      `Primary schema "${schema}" is not ready for pg_dump (exists=${primaryBefore.exists}, tables=[${primaryBefore.tables.join(',')}], schemaVersion=${primaryBefore.schemaVersion}, campaigns=${primaryBefore.latestRows.length}).`,
    );
  }
  const primaryDigest = computeSchemaDigest(primaryBefore);

  const restoreSchemaExistedBefore = schemaExists(tools, restoreTarget, schema, redactor);
  if (restoreSchemaExistedBefore) {
    throw new Error(
      `Restore database already contains schema "${schema}". Refusing to overwrite existing schema; provide a fresh isolated restore database or unique dedicated schema.`,
    );
  }

  const dumpFilePath = path.join(workDir, `${schema}.dump`);
  const dumpRes = runPgDump(tools, primaryTarget, { schema, dumpFilePath, redactor });
  const dumpFileExists = dumpRes.ok && fs.existsSync(dumpFilePath);
  const dumpSizeBytes = dumpFileExists ? fs.statSync(dumpFilePath).size : 0;
  const dumpSha256 = dumpFileExists && dumpSizeBytes > 0 ? sha256File(dumpFilePath) : '';

  let restoreRes = { ok: false, status: -1, stderr: 'pg_dump failed' };
  let restoreAfter = null;
  let restoreDigest = '';
  if (dumpFileExists && dumpSizeBytes > 0) {
    restoreRes = runPgRestore(tools, restoreTarget, { dumpFilePath, redactor });
    if (restoreRes.ok) {
      restoreAfter = inspectPgCheckpointSchema(tools, restoreTarget, schema, redactor);
      restoreDigest = computeSchemaDigest(restoreAfter);
    }
  }

  const primaryPubAfter = listSchemaTables(tools, primaryTarget, 'public', redactor);
  const restorePubAfter = listSchemaTables(tools, restoreTarget, 'public', redactor);
  const publicUntouched =
    sameOrderedList(primaryPubAfter, primaryPubBaseline)
    && sameOrderedList(restorePubAfter, restorePubBaseline);

  const restoreTablesExact = Boolean(restoreAfter && sameOrderedList(restoreAfter.tables, REQUIRED_CHECKPOINT_TABLES));
  const positiveOk =
    dumpRes.ok
    && dumpFileExists
    && dumpSizeBytes > 0
    && restoreRes.ok
    && Boolean(restoreAfter?.exists)
    && restoreTablesExact
    && restoreAfter?.schemaVersion === 1
    && restoreAfter?.latestRows.length === primaryBefore.latestRows.length
    && restoreAfter?.revisionRows.length === primaryBefore.revisionRows.length
    && restoreDigest === primaryDigest
    && publicUntouched;

  recorder.assert(
    lane,
    'p6a-11-pg-dump-restore-verify',
    'Real pg_dump and pg_restore into second isolated DB preserve exact 3 tables, schema_version=1, row counts, and SHA-256 digests without touching public',
    positiveOk,
    `dumpOk=${dumpRes.ok}, dumpBytes=${dumpSizeBytes}, restoreOk=${restoreRes.ok}, campaigns=${restoreAfter?.latestRows.length ?? 0}, revisions=${restoreAfter?.revisionRows.length ?? 0}, digestMatch=${restoreDigest === primaryDigest}, publicUntouched=${publicUntouched}`,
  );

  // Negative 1: corrupted/truncated dump must fail closed.
  const corruptedDumpPath = path.join(workDir, `${schema}-corrupted.dump`);
  fs.writeFileSync(corruptedDumpPath, Buffer.from('NOT-A-VALID-PGDUMP-ARCHIVE-CORRUPTED', 'utf8'));
  const corruptedRes = runPgRestore(tools, restoreTarget, { dumpFilePath: corruptedDumpPath, redactor });

  // Negative 2: re-restoring into an already populated schema without --clean must fail closed
  // under --exit-on-error --single-transaction without damaging existing restored rows.
  const duplicateRestoreRes = runPgRestore(tools, restoreTarget, { dumpFilePath, redactor });
  const restoreAfterNeg = inspectPgCheckpointSchema(tools, restoreTarget, schema, redactor);
  const digestStillIntact = computeSchemaDigest(restoreAfterNeg) === primaryDigest;
  const restorePubAfterNeg = listSchemaTables(tools, restoreTarget, 'public', redactor);
  const publicStillUntouched = sameOrderedList(restorePubAfterNeg, restorePubBaseline);

  const negativeOk =
    !corruptedRes.ok
    && corruptedRes.status !== 0
    && !duplicateRestoreRes.ok
    && duplicateRestoreRes.status !== 0
    && digestStillIntact
    && publicStillUntouched;

  recorder.assert(
    lane,
    'p6a-12-pg-restore-neg-cases',
    'pg_restore fails closed on corrupted dump and on already-populated target schema while preserving restored data intact',
    negativeOk,
    `corruptedExit=${corruptedRes.status}, duplicateExit=${duplicateRestoreRes.status}, digestIntact=${digestStillIntact}, publicUntouched=${publicStillUntouched}`,
  );

  return {
    schema,
    dumpSizeBytes,
    dumpSha256,
    primaryCampaignCount: primaryBefore.latestRows.length,
    primaryRevisionCount: primaryBefore.revisionRows.length,
    restoreCampaignCount: restoreAfter?.latestRows.length ?? 0,
    restoreRevisionCount: restoreAfter?.revisionRows.length ?? 0,
    primaryDigest,
    restoreDigest,
    publicUntouched: publicUntouched && publicStillUntouched,
  };
}

function parseStandaloneArgs(argv) {
  const args = {
    schema: process.env[ENV_PG_SCHEMA] || '',
    pgBinDir: process.env[ENV_PG_BIN_DIR] || DEFAULT_PG_BIN_DIR,
    outDir: '',
    keepTemp: false,
    help: false,
  };
  for (let i = 0; i < argv.length; i += 1) {
    const token = argv[i];
    const next = () => {
      if (i + 1 >= argv.length) throw new Error(`Missing value for argument: ${token}`);
      i += 1;
      return argv[i];
    };
    switch (token) {
      case '--schema':
        args.schema = next();
        break;
      case '--pg-bin-dir':
        args.pgBinDir = next();
        break;
      case '--out-dir':
        args.outDir = next();
        break;
      case '--keep-temp':
        args.keepTemp = true;
        break;
      case '--help':
      case '-h':
        args.help = true;
        break;
      default:
        throw new Error(`Unknown argument: ${token}`);
    }
  }
  return args;
}

function printStandaloneHelp() {
  console.log(`Phase 6A Standalone PostgreSQL Backup/Restore Verifier

Usage:
  node multiplayer/browser-tests/phase6a/verify-pg-backup-restore.mjs --schema <dedicated_schema> [options]

Required Environment Variables (NEVER pass credentials on CLI):
  ${ENV_PG_PRIMARY_CONN}   Npgsql connection string for Primary isolated test DB (non-5432)
  ${ENV_PG_RESTORE_CONN}   Npgsql connection string for Restore isolated fresh DB (non-5432, distinct DB)

Options:
  --schema <name>        Dedicated non-public PostgreSQL schema to dump & restore (or env ${ENV_PG_SCHEMA})
  --pg-bin-dir <path>    PostgreSQL 18 client tools directory (default: ${DEFAULT_PG_BIN_DIR})
  --out-dir <path>       Output directory for backup-restore-summary.json
  --keep-temp            Preserve temporary dump files outside repo after exit
  -h, --help             Show this help
`);
}

async function runStandalone() {
  const args = parseStandaloneArgs(process.argv.slice(2));
  if (args.help) {
    printStandaloneHelp();
    process.exit(0);
  }
  if (!args.schema) {
    throw new Error(`Missing required --schema <dedicated_schema> (or env ${ENV_PG_SCHEMA}).`);
  }

  const redactor = new Phase6ARedactor();
  const recorder = new AssertionRecorder(redactor);
  const primaryTarget = parseNpgsqlConnectionString(process.env[ENV_PG_PRIMARY_CONN] || '', ENV_PG_PRIMARY_CONN);
  const restoreTarget = parseNpgsqlConnectionString(process.env[ENV_PG_RESTORE_CONN] || '', ENV_PG_RESTORE_CONN);
  registerPgSecrets(redactor, primaryTarget, restoreTarget);
  validateIsolatedPgTargets(primaryTarget, restoreTarget, args.schema);

  const tools = resolvePgClientTools(args.pgBinDir);
  const stamp = makeTimestamp();
  const outDir = args.outDir
    ? path.resolve(args.outDir)
    : path.join(process.env.LOCALAPPDATA || process.env.TEMP || path.resolve('.'), 'trpg-phase6a-backup-runs', stamp);
  fs.mkdirSync(outDir, { recursive: true });
  const tempRoot = createTempWorkDir('trpg-phase6a-pgdump-');

  let exitCode = 0;
  let evidence = null;
  let fatalError = null;
  try {
    evidence = runPgBackupRestoreVerification({
      tools,
      primaryTarget,
      restoreTarget,
      schema: args.schema,
      workDir: tempRoot,
      recorder,
      redactor,
      lane: 'backup-restore',
    });
  } catch (err) {
    fatalError = redactor.sanitize(err instanceof Error ? err.message : String(err));
    recorder.record('backup-restore', 'p6a-backup-fatal', 'Backup/restore verifier aborted with error', false, fatalError);
    exitCode = 1;
  } finally {
    if (!args.keepTemp) {
      safeRemoveDir(tempRoot);
    }
  }

  const report = {
    startedAt: new Date().toISOString(),
    schema: args.schema,
    evidence,
    ...(fatalError ? { error: fatalError } : {}),
    assertions: recorder.records,
    summary: recorder.summary(),
  };
  if (report.summary.failed > 0 || report.summary.total === 0) {
    exitCode = 1;
  }

  const serialized = JSON.stringify(report, null, 2);
  redactor.assertTextSecretFree(serialized, 'backup-restore-summary.json');
  const summaryPath = path.join(outDir, 'backup-restore-summary.json');
  fs.writeFileSync(summaryPath, serialized, 'utf8');
  console.log(`Backup/Restore Summary: ${report.summary.passed} PASS / ${report.summary.failed} FAIL -> ${summaryPath}`);
  process.exit(exitCode);
}

const isDirectEntry = process.argv[1] && import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href;
if (isDirectEntry) {
  runStandalone().catch((err) => {
    console.error(`Phase 6A backup/restore verifier error: ${err instanceof Error ? err.message : String(err)}`);
    process.exit(1);
  });
}

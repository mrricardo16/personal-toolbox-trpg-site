import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import {
  Redactor,
  sleep,
  waitForHttpReady,
} from '../../phase5c/lib/runtime.mjs';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);

export const DEFAULT_PG_BIN_DIR = 'C:/Program Files/PostgreSQL/18/bin';
export const ENV_PG_PRIMARY_CONN = 'TRPG_PHASE6A_PG_PRIMARY_CONNECTION_STRING';
export const ENV_PG_RESTORE_CONN = 'TRPG_PHASE6A_PG_RESTORE_CONNECTION_STRING';
export const ENV_PG_SCHEMA = 'TRPG_PHASE6A_PG_SCHEMA';
export const ENV_PG_BIN_DIR = 'TRPG_PHASE6A_PG_BIN_DIR';

export const REQUIRED_CHECKPOINT_TABLES = Object.freeze([
  'campaign_checkpoint_revisions',
  'campaign_checkpoints',
  'persistence_schema_metadata',
]);

const SCHEMA_IDENT_REGEX = /^[a-z_][a-z0-9_]{0,62}$/;
const HARNESS_SCHEMA_REGEX = /^trpg_p6a_[0-9]{8}_[0-9]{6}_[0-9a-f]{4}$/;
const FORBIDDEN_DATABASES = new Set(['postgres', 'template0', 'template1']);
const LOOPBACK_HOSTS = new Set(['127.0.0.1', 'localhost', '::1']);
const SQLITE_SIDECAR_SUFFIXES = ['-wal', '-shm', '-journal'];

export function resolvePhase6aDir() {
  return path.resolve(__dirname, '..');
}

export function resolveRepoRootFromPhase6a() {
  // multiplayer/browser-tests/phase6a/lib -> repo root (4 levels up)
  return path.resolve(__dirname, '..', '..', '..', '..');
}

export class Phase6ARedactor extends Redactor {
  sanitize(text) {
    let output = super.sanitize(text);
    output = output.replace(/(?:Password|Pwd)\s*=\s*[^;\r\n]+/gi, 'Password=[REDACTED]');
    output = output.replace(/postgres(?:ql)?:\/\/[^\s"'`]+/gi, 'postgresql://[REDACTED]');
    output = output.replace(/Host\s*=\s*[^;\r\n]+(?:;[^;\r\n]*){1,10}/gi, '[REDACTED_PG_CONNECTION_STRING]');
    return output;
  }

  assertTextSecretFree(text, label = 'output') {
    const raw = String(text ?? '');
    for (const secret of this._secrets) {
      if (secret && raw.includes(secret)) {
        throw new Error(`Security violation: registered secret leaked into ${label}.`);
      }
    }
  }
}

export function isValidDedicatedSchemaName(schema) {
  if (typeof schema !== 'string' || !SCHEMA_IDENT_REGEX.test(schema)) {
    return false;
  }
  if (schema === 'public' || schema === 'information_schema' || schema.startsWith('pg_')) {
    return false;
  }
  return true;
}

export function isHarnessOwnedSchemaName(schema) {
  return typeof schema === 'string' && HARNESS_SCHEMA_REGEX.test(schema);
}

export function generateDedicatedSchemaName(timestamp) {
  const cleanStamp = String(timestamp).replace(/[^0-9]/g, '').slice(0, 14);
  const datePart = cleanStamp.slice(0, 8).padEnd(8, '0');
  const timePart = cleanStamp.slice(8, 14).padEnd(6, '0');
  const suffix = crypto.randomBytes(2).toString('hex');
  return `trpg_p6a_${datePart}_${timePart}_${suffix}`;
}

/**
 * Parses a single-line Npgsql key=value; connection string into structured fields
 * without ever logging or echoing secret values.
 */
export function parseNpgsqlConnectionString(raw, envVarName) {
  if (typeof raw !== 'string' || raw.trim().length === 0) {
    throw new Error(`Missing required environment variable ${envVarName}.`);
  }
  if (/[\0\r\n]/.test(raw)) {
    throw new Error(`${envVarName} must be a single-line Npgsql connection string.`);
  }

  const pairs = new Map();
  let i = 0;
  const len = raw.length;

  while (i < len) {
    while (i < len && (raw[i] === ';' || raw[i] === ' ' || raw[i] === '\t')) i += 1;
    if (i >= len) break;

    const eqIdx = raw.indexOf('=', i);
    if (eqIdx === -1) {
      throw new Error(`${envVarName} contains a malformed segment without '='.`);
    }
    const key = raw.slice(i, eqIdx).trim().toLowerCase().replace(/\s+/g, '');
    i = eqIdx + 1;

    while (i < len && (raw[i] === ' ' || raw[i] === '\t')) i += 1;
    let value = '';
    if (i < len && (raw[i] === '"' || raw[i] === "'")) {
      const quote = raw[i];
      i += 1;
      while (i < len) {
        if (raw[i] === quote) {
          if (i + 1 < len && raw[i + 1] === quote) {
            value += quote;
            i += 2;
            continue;
          }
          i += 1;
          break;
        }
        value += raw[i];
        i += 1;
      }
      while (i < len && raw[i] !== ';') i += 1;
    } else {
      const semiIdx = raw.indexOf(';', i);
      if (semiIdx === -1) {
        value = raw.slice(i).trim();
        i = len;
      } else {
        value = raw.slice(i, semiIdx).trim();
        i = semiIdx + 1;
      }
    }

    if (key) {
      pairs.set(key, value);
    }
  }

  const host = pairs.get('host') || pairs.get('server') || '';
  const portRaw = pairs.get('port') || '';
  const database = pairs.get('database') || pairs.get('initialcatalog') || '';
  const username = pairs.get('username') || pairs.get('userid') || pairs.get('user') || pairs.get('uid') || '';
  const password = pairs.get('password') ?? pairs.get('pwd') ?? '';
  const sslMode = pairs.get('sslmode') || '';
  const searchPath = pairs.get('searchpath') || '';

  if (!host || !LOOPBACK_HOSTS.has(host.toLowerCase())) {
    throw new Error(`${envVarName} must target a disposable loopback PostgreSQL host (127.0.0.1, localhost, or ::1).`);
  }

  const port = Number.parseInt(portRaw, 10);
  if (!portRaw || !Number.isInteger(port) || port < 1 || port > 65535) {
    throw new Error(`${envVarName} must specify an explicit non-default Port (1..65535, never 5432).`);
  }
  if (port === 5432) {
    throw new Error(`${envVarName} targets port 5432, which is forbidden to protect the existing local PostgreSQL service.`);
  }

  if (!database || FORBIDDEN_DATABASES.has(database.toLowerCase())) {
    throw new Error(`${envVarName} must target an isolated disposable test database (not postgres/template0/template1).`);
  }
  if (!username) {
    throw new Error(`${envVarName} must specify Username.`);
  }
  if (searchPath && !isValidDedicatedSchemaName(searchPath)) {
    throw new Error(`${envVarName} contains an unsafe or invalid SearchPath; use a dedicated non-public schema.`);
  }

  return {
    envVarName,
    rawConnectionString: raw.trim(),
    host,
    port,
    database,
    username,
    password,
    sslMode,
    searchPath,
  };
}

export function validateIsolatedPgTargets(primaryTarget, restoreTarget, dedicatedSchema) {
  if (!isValidDedicatedSchemaName(dedicatedSchema)) {
    throw new Error(
      `Invalid dedicated PostgreSQL schema "${dedicatedSchema}". Must match ^[a-z_][a-z0-9_]{0,62}$ and cannot be public, pg_*, or information_schema.`,
    );
  }
  if (primaryTarget.searchPath && primaryTarget.searchPath !== dedicatedSchema) {
    throw new Error(
      `${primaryTarget.envVarName} SearchPath conflicts with dedicated schema "${dedicatedSchema}". Omit SearchPath or match the dedicated schema.`,
    );
  }
  if (restoreTarget.searchPath && restoreTarget.searchPath !== dedicatedSchema) {
    throw new Error(
      `${restoreTarget.envVarName} SearchPath conflicts with dedicated schema "${dedicatedSchema}". Omit SearchPath or match the dedicated schema.`,
    );
  }

  const sameHost = primaryTarget.host.toLowerCase() === restoreTarget.host.toLowerCase();
  const samePort = primaryTarget.port === restoreTarget.port;
  const sameDb = primaryTarget.database.toLowerCase() === restoreTarget.database.toLowerCase();
  if (sameHost && samePort && sameDb) {
    throw new Error(
      `${ENV_PG_PRIMARY_CONN} and ${ENV_PG_RESTORE_CONN} must target two distinct isolated test databases (different Database name or different disposable Port).`,
    );
  }
}

export function registerPgSecrets(redactor, ...targets) {
  for (const target of targets) {
    if (!target) continue;
    redactor.register(target.rawConnectionString);
    if (target.password) {
      redactor.register(target.password);
    }
  }
}

export function resolvePgClientTools(pgBinDir = DEFAULT_PG_BIN_DIR) {
  const dir = path.resolve(pgBinDir);
  const ext = process.platform === 'win32' ? '.exe' : '';
  const tools = {
    dir,
    psql: path.join(dir, `psql${ext}`),
    pgDump: path.join(dir, `pg_dump${ext}`),
    pgRestore: path.join(dir, `pg_restore${ext}`),
  };

  for (const [name, exePath] of Object.entries(tools)) {
    if (name === 'dir') continue;
    if (!fs.existsSync(exePath)) {
      throw new Error(`Required PostgreSQL client tool "${name}" not found at: ${exePath}`);
    }
  }
  return tools;
}

export function buildLibpqEnv(pgTarget) {
  const env = { ...process.env };
  for (const key of Object.keys(env)) {
    if (key.startsWith('PG') || key.startsWith('TRPG_PHASE6A_PG_') || key === 'TRPG_TEST_POSTGRES_CONNECTION_STRING') {
      delete env[key];
    }
  }
  env.PGHOST = pgTarget.host;
  env.PGPORT = String(pgTarget.port);
  env.PGDATABASE = pgTarget.database;
  env.PGUSER = pgTarget.username;
  if (pgTarget.password) {
    env.PGPASSWORD = pgTarget.password;
  }
  if (pgTarget.sslMode) {
    env.PGSSLMODE = pgTarget.sslMode;
  }
  env.PGCONNECT_TIMEOUT = '15';
  return env;
}

export function runPsql(tools, pgTarget, sql, { timeoutMs = 30_000, redactor = null } = {}) {
  const result = spawnSync(
    tools.psql,
    ['-X', '--no-psqlrc', '-v', 'ON_ERROR_STOP=1', '-q', '-t', '-A', '-F', '|', '-c', sql],
    {
      encoding: 'utf8',
      windowsHide: true,
      timeout: timeoutMs,
      env: buildLibpqEnv(pgTarget),
    },
  );

  const sanitize = (s) => (redactor ? redactor.sanitize(s) : String(s ?? ''));
  return {
    status: result.status ?? -1,
    stdout: sanitize(result.stdout || '').trim(),
    stderr: sanitize(result.stderr || '').trim(),
    ok: result.status === 0 && !result.error,
    error: result.error ? sanitize(result.error.message) : null,
  };
}

export function runPgDump(tools, pgTarget, { schema, dumpFilePath, timeoutMs = 60_000, redactor = null }) {
  if (!isValidDedicatedSchemaName(schema)) {
    throw new Error(`Refused pg_dump for unsafe schema "${schema}".`);
  }
  fs.mkdirSync(path.dirname(dumpFilePath), { recursive: true });
  const result = spawnSync(
    tools.pgDump,
    [
      '--format=custom',
      `--schema=${schema}`,
      '--no-owner',
      '--no-privileges',
      '--file',
      dumpFilePath,
    ],
    {
      encoding: 'utf8',
      windowsHide: true,
      timeout: timeoutMs,
      env: buildLibpqEnv(pgTarget),
    },
  );
  const sanitize = (s) => (redactor ? redactor.sanitize(s) : String(s ?? ''));
  return {
    status: result.status ?? -1,
    stdout: sanitize(result.stdout || '').trim(),
    stderr: sanitize(result.stderr || '').trim(),
    ok: result.status === 0 && !result.error,
    error: result.error ? sanitize(result.error.message) : null,
  };
}

export function runPgRestore(tools, pgTarget, { dumpFilePath, timeoutMs = 60_000, redactor = null }) {
  // pg_restore requires -d <database> to connect directly rather than writing SQL to stdout.
  // Credentials (PGHOST/PGPORT/PGUSER/PGPASSWORD) remain exclusively in environment variables.
  const result = spawnSync(
    tools.pgRestore,
    [
      '--no-owner',
      '--no-privileges',
      '--exit-on-error',
      '--single-transaction',
      '-d',
      pgTarget.database,
      dumpFilePath,
    ],
    {
      encoding: 'utf8',
      windowsHide: true,
      timeout: timeoutMs,
      env: buildLibpqEnv(pgTarget),
    },
  );
  const sanitize = (s) => (redactor ? redactor.sanitize(s) : String(s ?? ''));
  return {
    status: result.status ?? -1,
    stdout: sanitize(result.stdout || '').trim(),
    stderr: sanitize(result.stderr || '').trim(),
    ok: result.status === 0 && !result.error,
    error: result.error ? sanitize(result.error.message) : null,
  };
}

export function listSchemaTables(tools, pgTarget, schema, redactor) {
  if (!SCHEMA_IDENT_REGEX.test(schema)) {
    throw new Error(`Invalid schema identifier "${schema}".`);
  }
  const sql = `SELECT tablename FROM pg_catalog.pg_tables WHERE schemaname = '${schema}' ORDER BY tablename ASC;`;
  const res = runPsql(tools, pgTarget, sql, { redactor });
  if (!res.ok) {
    throw new Error(`Failed to list tables in schema "${schema}" (exit=${res.status}): ${res.stderr || res.error}`);
  }
  return res.stdout ? res.stdout.split(/\r?\n/).map((line) => line.trim()).filter(Boolean) : [];
}

export function schemaExists(tools, pgTarget, schema, redactor) {
  if (!SCHEMA_IDENT_REGEX.test(schema)) {
    throw new Error(`Invalid schema identifier "${schema}".`);
  }
  const sql = `SELECT 1 FROM information_schema.schemata WHERE schema_name = '${schema}';`;
  const res = runPsql(tools, pgTarget, sql, { redactor });
  if (!res.ok) {
    throw new Error(`Failed to probe schema "${schema}" (exit=${res.status}): ${res.stderr || res.error}`);
  }
  return res.stdout.trim() === '1';
}

export function createDedicatedSchema(tools, pgTarget, schema, redactor) {
  if (!isValidDedicatedSchemaName(schema)) {
    throw new Error(`Refused to create unsafe schema "${schema}".`);
  }
  const res = runPsql(tools, pgTarget, `CREATE SCHEMA "${schema}";`, { redactor });
  if (!res.ok) {
    throw new Error(`Failed to create dedicated schema "${schema}" (exit=${res.status}): ${res.stderr || res.error}`);
  }
}

export function dropHarnessSchemaIfOwned(tools, pgTarget, schema, redactor) {
  if (!isHarnessOwnedSchemaName(schema)) {
    return false;
  }
  const res = runPsql(tools, pgTarget, `DROP SCHEMA IF EXISTS "${schema}" CASCADE;`, { redactor });
  return res.ok;
}

/**
 * Queries sanitized metadata & SHA-256 digests (never payload bodies, proofs, or verifiers)
 * for checkpoint parity verification between Primary and Restore PostgreSQL databases.
 */
export function inspectPgCheckpointSchema(tools, pgTarget, schema, redactor) {
  if (!isValidDedicatedSchemaName(schema)) {
    throw new Error(`Refused to inspect unsafe schema "${schema}".`);
  }
  const exists = schemaExists(tools, pgTarget, schema, redactor);
  if (!exists) {
    return { exists: false, tables: [], schemaVersion: null, latestRows: [], revisionRows: [] };
  }

  const tables = listSchemaTables(tools, pgTarget, schema, redactor);
  if (tables.length === 0) {
    return { exists: true, tables, schemaVersion: null, latestRows: [], revisionRows: [] };
  }

  const metaRes = runPsql(
    tools,
    pgTarget,
    `SELECT id, schema_version FROM "${schema}"."persistence_schema_metadata" ORDER BY id ASC;`,
    { redactor },
  );
  if (!metaRes.ok) {
    throw new Error(`Failed to read persistence_schema_metadata in "${schema}": ${metaRes.stderr || metaRes.error}`);
  }
  const metaLines = metaRes.stdout ? metaRes.stdout.split(/\r?\n/).filter(Boolean) : [];
  const schemaVersion = metaLines.length === 1 && metaLines[0].startsWith('1|')
    ? Number.parseInt(metaLines[0].split('|')[1], 10)
    : null;

  const latestSql = [
    'SELECT campaign_id, room_id, schema_version, checkpoint_revision, game_revision, room_revision,',
    "  COALESCE(scenario_id, ''), COALESCE(scenario_version::text, ''), COALESCE(scenario_sha256, ''),",
    '  payload_sha256, payload_bytes',
    `FROM "${schema}"."campaign_checkpoints"`,
    'ORDER BY campaign_id COLLATE "C" ASC;',
  ].join(' ');
  const latestRes = runPsql(tools, pgTarget, latestSql, { redactor });
  if (!latestRes.ok) {
    throw new Error(`Failed to inspect campaign_checkpoints in "${schema}": ${latestRes.stderr || latestRes.error}`);
  }
  const latestRows = latestRes.stdout
    ? latestRes.stdout.split(/\r?\n/).filter(Boolean).map((line) => {
      const [
        campaignId, roomId, rowSchemaVersion, checkpointRevision, gameRevision, roomRevision,
        scenarioId, scenarioVersion, scenarioSha256, payloadSha256, payloadBytes,
      ] = line.split('|');
      return {
        campaignId,
        roomId,
        schemaVersion: Number.parseInt(rowSchemaVersion, 10),
        checkpointRevision: Number.parseInt(checkpointRevision, 10),
        gameRevision: Number.parseInt(gameRevision, 10),
        roomRevision: Number.parseInt(roomRevision, 10),
        scenarioId,
        scenarioVersion,
        scenarioSha256,
        payloadSha256,
        payloadBytes: Number.parseInt(payloadBytes, 10),
      };
    })
    : [];

  const revSql = [
    'SELECT campaign_id, checkpoint_revision, room_id, schema_version, game_revision, room_revision,',
    '  payload_sha256, payload_bytes',
    `FROM "${schema}"."campaign_checkpoint_revisions"`,
    'ORDER BY campaign_id COLLATE "C" ASC, checkpoint_revision ASC;',
  ].join(' ');
  const revRes = runPsql(tools, pgTarget, revSql, { redactor });
  if (!revRes.ok) {
    throw new Error(`Failed to inspect campaign_checkpoint_revisions in "${schema}": ${revRes.stderr || revRes.error}`);
  }
  const revisionRows = revRes.stdout
    ? revRes.stdout.split(/\r?\n/).filter(Boolean).map((line) => {
      const [
        campaignId, checkpointRevision, roomId, rowSchemaVersion, gameRevision, roomRevision,
        payloadSha256, payloadBytes,
      ] = line.split('|');
      return {
        campaignId,
        checkpointRevision: Number.parseInt(checkpointRevision, 10),
        roomId,
        schemaVersion: Number.parseInt(rowSchemaVersion, 10),
        gameRevision: Number.parseInt(gameRevision, 10),
        roomRevision: Number.parseInt(roomRevision, 10),
        payloadSha256,
        payloadBytes: Number.parseInt(payloadBytes, 10),
      };
    })
    : [];

  return {
    exists: true,
    tables,
    schemaVersion,
    latestRows,
    revisionRows,
  };
}

export function computeSchemaDigest(inspection) {
  const canonical = JSON.stringify({
    tables: inspection.tables,
    schemaVersion: inspection.schemaVersion,
    latestRows: inspection.latestRows,
    revisionRows: inspection.revisionRows,
  });
  return crypto.createHash('sha256').update(canonical, 'utf8').digest('hex');
}

export function sha256File(filePath) {
  const hash = crypto.createHash('sha256');
  hash.update(fs.readFileSync(filePath));
  return hash.digest('hex');
}

export function findSqliteSidecars(sqlitePath) {
  return SQLITE_SIDECAR_SUFFIXES
    .map((suffix) => `${sqlitePath}${suffix}`)
    .filter((candidate) => fs.existsSync(candidate));
}

export async function createVerifiedOfflineSqliteBackup(sqlitePath, backupDir, backupFileName = 'offline-campaign-backup.sqlite') {
  if (!fs.existsSync(sqlitePath)) {
    throw new Error(`Source SQLite file does not exist: ${sqlitePath}`);
  }

  // Wait briefly for OS handle cleanup after Kestrel exits, then strictly verify zero sidecars.
  const deadline = Date.now() + 3000;
  let sidecars = findSqliteSidecars(sqlitePath);
  while (sidecars.length > 0 && Date.now() < deadline) {
    await sleep(100);
    sidecars = findSqliteSidecars(sqlitePath);
  }
  if (sidecars.length > 0) {
    throw new Error(
      `Refused offline SQLite file copy because active sidecars remain after server stop: ${sidecars.map((p) => path.basename(p)).join(', ')}`,
    );
  }

  fs.mkdirSync(backupDir, { recursive: true });
  const backupPath = path.join(backupDir, backupFileName);
  fs.copyFileSync(sqlitePath, backupPath);

  const backupSidecars = findSqliteSidecars(backupPath);
  if (backupSidecars.length > 0) {
    throw new Error(`Offline backup unexpectedly has sidecar files: ${backupSidecars.map((p) => path.basename(p)).join(', ')}`);
  }

  const sha256 = sha256File(backupPath);
  const sizeBytes = fs.statSync(backupPath).size;
  const dirEntries = fs.readdirSync(backupDir).sort();
  return { backupPath, sha256, sizeBytes, dirEntries };
}

export function buildCleanDotnetEnv(overrides = {}) {
  const env = { ...process.env };
  for (const key of Object.keys(env)) {
    if (
      key.startsWith('CampaignPersistence__')
      || key.startsWith('TRPG_PHASE6A_PG_')
      || key === 'TRPG_TEST_POSTGRES_CONNECTION_STRING'
      || key.startsWith('PG')
    ) {
      delete env[key];
    }
  }
  return {
    ...env,
    DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER: '1',
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE: '1',
    MSBUILDDISABLENODEREUSE: '1',
    ...overrides,
  };
}

export function resolveProductionApiInvocation(repoRoot) {
  const apiProjectDir = path.join(repoRoot, 'multiplayer', 'server', 'src', 'Trpg.Multiplayer.Api');
  const dllPath = path.join(apiProjectDir, 'bin', 'Debug', 'net8.0', 'Trpg.Multiplayer.Api.dll');
  const csprojPath = path.join(apiProjectDir, 'Trpg.Multiplayer.Api.csproj');
  if (fs.existsSync(dllPath)) {
    return {
      cwd: apiProjectDir,
      mode: 'dll',
      buildArgs: (cliArgs) => [dllPath, ...cliArgs],
    };
  }
  return {
    cwd: apiProjectDir,
    mode: 'dotnet-run',
    buildArgs: (cliArgs) => ['run', '--no-restore', '--project', csprojPath, '--', ...cliArgs],
  };
}

export function runMigrationCli({ repoRoot, cliArgs, persistenceEnv, redactor, timeoutMs = 60_000 }) {
  const invocation = resolveProductionApiInvocation(repoRoot);
  const fullArgs = invocation.buildArgs(['migrate-checkpoints', ...cliArgs]);
  const env = buildCleanDotnetEnv({
    ASPNETCORE_ENVIRONMENT: 'Production',
    ...persistenceEnv,
  });

  const result = spawnSync('dotnet', fullArgs, {
    cwd: invocation.cwd,
    encoding: 'utf8',
    windowsHide: true,
    timeout: timeoutMs,
    env,
  });

  const rawStdout = result.stdout || '';
  const rawStderr = result.stderr || '';
  const safeStdout = redactor.sanitize(rawStdout).trim();
  const safeStderr = redactor.sanitize(rawStderr).trim();

  let parsedJson = null;
  const candidate = (result.status === 0 ? rawStdout : rawStderr).trim();
  const firstBrace = candidate.indexOf('{');
  const lastBrace = candidate.lastIndexOf('}');
  if (firstBrace !== -1 && lastBrace > firstBrace) {
    try {
      parsedJson = JSON.parse(candidate.slice(firstBrace, lastBrace + 1));
    } catch {
      parsedJson = null;
    }
  }

  return {
    exitCode: result.status ?? -1,
    rawStdout,
    rawStderr,
    safeStdout,
    safeStderr,
    json: parsedJson,
    invocationMode: invocation.mode,
    error: result.error ? redactor.sanitize(result.error.message) : null,
  };
}

export async function startKestrelWithPersistence({
  name,
  dllPath,
  cwd,
  apiPort,
  persistenceEnv,
  extraEnv = {},
  registry,
}) {
  const env = buildCleanDotnetEnv({
    ASPNETCORE_URLS: `http://127.0.0.1:${apiPort}`,
    ASPNETCORE_ENVIRONMENT: 'Production',
    ...persistenceEnv,
    ...extraEnv,
  });

  const entry = registry.spawnManaged(name, 'dotnet', [dllPath], { cwd, env });
  await waitForHttpReady(`http://127.0.0.1:${apiPort}/health`, {
    timeoutMs: 30_000,
    expectJsonOk: true,
    procEntry: entry,
  });
  return entry;
}

export function stripSearchPathFromConnectionString(rawConnStr) {
  return String(rawConnStr || '')
    .split(';')
    .filter((segment) => {
      const trimmed = segment.trim();
      if (!trimmed) return false;
      const eqIdx = trimmed.indexOf('=');
      if (eqIdx === -1) return true;
      const key = trimmed.slice(0, eqIdx).trim().toLowerCase().replace(/\s+/g, '');
      return key !== 'searchpath';
    })
    .join(';');
}

export function buildPostgresPersistenceEnv(pgTarget, schema, commandTimeoutSeconds = 30, { stripSearchPath = false } = {}) {
  const connStr = stripSearchPath
    ? stripSearchPathFromConnectionString(pgTarget.rawConnectionString)
    : pgTarget.rawConnectionString;
  return {
    CampaignPersistence__Provider: 'postgresql',
    CampaignPersistence__PostgresConnectionString: connStr,
    CampaignPersistence__PostgresSchema: schema,
    CampaignPersistence__CommandTimeoutSeconds: String(commandTimeoutSeconds),
  };
}

export function buildSqlitePersistenceEnv(sqlitePath) {
  return {
    CampaignPersistence__DatabasePath: sqlitePath,
  };
}

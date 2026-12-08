#!/usr/bin/env node
import fs from 'node:fs';
import path from 'node:path';
import {
  AssertionRecorder,
  DEFAULT_CHROME_PATH,
  DEFAULT_PLAYWRIGHT_PATH,
  ManagedProcessRegistry,
  captureSafeScreenshot,
  createTempWorkDir,
  getFreePort,
  loadPlaywright,
  makeTimestamp,
  prepareIsolatedFixtureServer,
  safeRemoveDir,
  startVite,
} from '../phase5c/lib/runtime.mjs';
import {
  DEFAULT_PG_BIN_DIR,
  ENV_PG_BIN_DIR,
  ENV_PG_PRIMARY_CONN,
  ENV_PG_RESTORE_CONN,
  ENV_PG_SCHEMA,
  Phase6ARedactor,
  REQUIRED_CHECKPOINT_TABLES,
  buildPostgresPersistenceEnv,
  buildSqlitePersistenceEnv,
  createDedicatedSchema,
  createVerifiedOfflineSqliteBackup,
  dropHarnessSchemaIfOwned,
  generateDedicatedSchemaName,
  inspectPgCheckpointSchema,
  isHarnessOwnedSchemaName,
  listSchemaTables,
  parseNpgsqlConnectionString,
  registerPgSecrets,
  resolvePgClientTools,
  resolveRepoRootFromPhase6a,
  runMigrationCli,
  runPsql,
  schemaExists,
  sha256File,
  startKestrelWithPersistence,
  validateIsolatedPgTargets,
} from './lib/pg-tools.mjs';
import {
  ALL_DISCOVERABLE_CLUE_MARKERS,
  KEEPER_ONLY_SECRETS,
  SCENARIO_ID,
  SCENARIO_VERSION,
  attachPageTrackers,
  attemptRejectedResumeViaUi,
  attemptScenarioInvestigation,
  auditViewerProjectionAndPrivacy,
  checkDomFreeOfMarkers,
  createRoomViaUi,
  declarePublicAction,
  enrichStepError,
  formatViewerAuditDetails,
  joinRoomViaUi,
  mutateHexProofLastChar,
  pinBuiltInScenario,
  probeResumeApiFromPage,
  readAuditLog,
  readTimelineSnapshot,
  resumeViaUi,
  saveCheckpointViaUi,
  saveSyntheticAiConfig,
  submitValidCharacterSheet,
  toggleReadyAndSyncAll,
  travelScenarioExit,
  waitForCondition,
  waitForNarrativeSynced,
  waitForRoomRosterSynced,
  waitForText,
} from './lib/browser-helpers.mjs';
import { runPgBackupRestoreVerification } from './verify-pg-backup-restore.mjs';

const SYNTHETIC_FIXTURE_KEY = 'SYNTHETIC-PHASE6A-LOCAL-FIXTURE-KEY-ONLY';
const DUMMY_CLI_SECRET = 'DUMMY-PHASE6A-CLI-FORBIDDEN-SECRET-999';
const SHA256_HEX_PATTERN = /^[0-9a-f]{64}$/;

function parsePhase6aCliArgs(argv) {
  const args = {
    playwrightPath: process.env.PLAYWRIGHT_PATH || DEFAULT_PLAYWRIGHT_PATH,
    chromePath: process.env.CHROME_PATH || DEFAULT_CHROME_PATH,
    pgBinDir: process.env[ENV_PG_BIN_DIR] || DEFAULT_PG_BIN_DIR,
    schema: process.env[ENV_PG_SCHEMA] || '',
    outDir: '',
    fixtureDelayMs: 400,
    headed: false,
    keepTemp: false,
    help: false,
  };

  for (let i = 0; i < argv.length; i += 1) {
    const token = argv[i];
    const next = () => {
      if (i + 1 >= argv.length) {
        throw new Error(`Missing value for argument: ${token}`);
      }
      i += 1;
      return argv[i];
    };

    switch (token) {
      case '--playwright-path':
        args.playwrightPath = next();
        break;
      case '--chrome-path':
        args.chromePath = next();
        break;
      case '--pg-bin-dir':
        args.pgBinDir = next();
        break;
      case '--schema':
        args.schema = next();
        break;
      case '--out-dir':
        args.outDir = next();
        break;
      case '--fixture-delay-ms': {
        const parsed = Number.parseInt(next(), 10);
        if (!Number.isFinite(parsed) || parsed < 0 || parsed > 10_000) {
          throw new Error('--fixture-delay-ms must be an integer between 0 and 10000.');
        }
        args.fixtureDelayMs = parsed;
        break;
      }
      case '--headed':
        args.headed = true;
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

function printHelp() {
  console.log(`Phase 6A Browser Regression & PostgreSQL Migration/Backup/Restore Acceptance Runner

Usage:
  node multiplayer/browser-tests/phase6a/run-phase6a-acceptance.mjs [options]

Required Environment Variables (NEVER pass credentials on CLI):
  ${ENV_PG_PRIMARY_CONN}   Disposable loopback PG connection string for Primary test DB (non-5432)
  ${ENV_PG_RESTORE_CONN}   Disposable loopback PG connection string for Restore fresh test DB (non-5432, distinct DB)

Optional Environment Variables / CLI Options:
  --schema <name>                Dedicated non-public schema (or env ${ENV_PG_SCHEMA}; default auto trpg_p6a_<stamp>_<rand>)
  --pg-bin-dir <path>            PostgreSQL 18 client tools dir (default: ${DEFAULT_PG_BIN_DIR})
  --playwright-path <path>       Playwright module path (default: ${DEFAULT_PLAYWRIGHT_PATH})
  --chrome-path <path>           Chrome executable path (default: ${DEFAULT_CHROME_PATH})
  --out-dir <path>               Output directory for summary.json and safe screenshots
  --fixture-delay-ms <0..10000>  Synthetic AI gateway delay in ms (default: 400)
  --headed                       Show Chrome windows during execution
  --keep-temp                    Keep temporary files and harness-generated schemas after exit
  -h, --help                     Show this help
`);
}

function sameOrderedList(a, b) {
  return Array.isArray(a) && Array.isArray(b) && a.length === b.length && a.every((v, idx) => v === b[idx]);
}

function recordInvestigationState(state, res) {
  state.hasAttempt = true;
  state.lastActionId = res.actionId;
  state.lastPassed = res.passed;
  state.clues = res.discoveredClueIds;
}

async function generateDeterministicNarrativeRound({
  hostPage,
  allPages,
  expectedSequence,
  expectedDeclarationsCount,
  actorLabel = 'host',
}) {
  for (const p of allPages) {
    await waitForText(p.locator('[data-testid="narrative-batch-count"]'), `${expectedDeclarationsCount} 人已提交`, 15_000);
  }
  await waitForCondition(
    async () => await hostPage.locator('[data-testid="narrative-generate-button"]').isEnabled(),
    `[${actorLabel}] generate button enabled for round ${expectedSequence}`,
    10_000,
  );
  await hostPage.locator('[data-testid="narrative-generate-button"]').click();

  const snapshots = [];
  for (const p of allPages) {
    await p.locator(`[data-testid="ai-narrative-entry-${expectedSequence}"]`).waitFor({ state: 'visible', timeout: 15_000 });
    await waitForText(p.locator('[data-testid="ai-narrative-sequence"]'), `序号 ${expectedSequence}`, 15_000);
    await waitForText(p.locator('[data-testid="narrative-batch-state"]'), '空闲', 15_000);
    snapshots.push(await readTimelineSnapshot(p));
  }

  const synced = snapshots.every((s) =>
    s.items.length === expectedSequence
    && s.items[expectedSequence - 1].testId === `ai-narrative-entry-${expectedSequence}`
    && s.items[expectedSequence - 1].hasLatestBadge
    && s.items[expectedSequence - 1].latestText === '最新'
    && s.items.every((item, idx) => item.text === snapshots[0].items[idx].text));

  return { synced, snapshots };
}

async function auditAllThreePlayers({
  hostPage,
  alicePage,
  bobPage,
  roomId,
  invState,
  bgHost,
  bgAlice,
  bgBob,
  runtimeSecretMarkers,
}) {
  const allPrivateBgs = [bgHost, bgAlice, bgBob];
  const [hostAudit, aliceAudit, bobAudit] = await Promise.all([
    auditViewerProjectionAndPrivacy({
      page: hostPage,
      roomId,
      expectLastAttempt: invState.host.hasAttempt,
      expectedActionId: invState.host.lastActionId,
      expectedPassed: invState.host.lastPassed,
      expectedAuthorizedClueIds: invState.host.clues,
      otherPrivateBackgrounds: [bgAlice, bgBob],
      extraForbiddenDomMarkers: runtimeSecretMarkers,
      checkNarrativeClean: true,
      allPrivateBackgrounds: allPrivateBgs,
    }),
    auditViewerProjectionAndPrivacy({
      page: alicePage,
      roomId,
      expectLastAttempt: invState.alice.hasAttempt,
      expectedActionId: invState.alice.lastActionId,
      expectedPassed: invState.alice.lastPassed,
      expectedAuthorizedClueIds: invState.alice.clues,
      otherPrivateBackgrounds: [bgHost, bgBob],
      extraForbiddenDomMarkers: runtimeSecretMarkers,
      checkNarrativeClean: true,
      allPrivateBackgrounds: allPrivateBgs,
    }),
    auditViewerProjectionAndPrivacy({
      page: bobPage,
      roomId,
      expectLastAttempt: invState.bob.hasAttempt,
      expectedActionId: invState.bob.lastActionId,
      expectedPassed: invState.bob.lastPassed,
      expectedAuthorizedClueIds: invState.bob.clues,
      otherPrivateBackgrounds: [bgHost, bgAlice],
      extraForbiddenDomMarkers: runtimeSecretMarkers,
      checkNarrativeClean: true,
      allPrivateBackgrounds: allPrivateBgs,
    }),
  ]);
  return {
    allOk: hostAudit.allOk && aliceAudit.allOk && bobAudit.allOk,
    audits: { host: hostAudit, alice: aliceAudit, bob: bobAudit },
  };
}

async function main() {
  const args = parsePhase6aCliArgs(process.argv.slice(2));
  if (args.help) {
    printHelp();
    process.exit(0);
  }

  const repoRoot = resolveRepoRootFromPhase6a();
  const stamp = makeTimestamp();
  const dedicatedSchema = args.schema || generateDedicatedSchemaName(stamp);
  const outDir = args.outDir
    ? path.resolve(args.outDir)
    : path.join(process.env.LOCALAPPDATA || process.env.TEMP || path.resolve('.'), 'trpg-phase6a-runs', stamp);
  fs.mkdirSync(outDir, { recursive: true });

  const redactor = new Phase6ARedactor();
  redactor.register(SYNTHETIC_FIXTURE_KEY);
  redactor.register(DUMMY_CLI_SECRET);

  const recorder = new AssertionRecorder(redactor);
  const registry = new ManagedProcessRegistry(redactor);
  const tempRoot = createTempWorkDir('trpg-phase6a-');

  let primaryTarget = null;
  let restoreTarget = null;
  let pgTools = null;
  let browser = null;
  let kestrelProc = null;
  let viteProc = null;
  let contexts = [];
  let namedPages = [];
  let createdPrimarySchema = false;
  let createdRestoreSchema = false;
  let exitCode = 0;

  const lane = 'phase6a';
  const stepCtx = { step: 'preflight', actor: 'runner' };
  const evidence = {
    schema: dedicatedSchema,
    sqliteOfflineBackup: null,
    migrationCli: null,
    primaryPgAfterRound3: null,
    backupRestore: null,
    restoredPgAfterRound4: null,
    sanitizedAuditEntryCount: 0,
  };

  let shuttingDown = false;
  const cleanupAll = async () => {
    if (shuttingDown) return;
    shuttingDown = true;
    for (const ctx of contexts) {
      await ctx.close().catch(() => {});
    }
    contexts = [];
    if (browser) {
      await browser.close().catch(() => {});
      browser = null;
    }
    await registry.stopAll();
    if (!args.keepTemp && pgTools && isHarnessOwnedSchemaName(dedicatedSchema)) {
      if (createdRestoreSchema && restoreTarget) {
        dropHarnessSchemaIfOwned(pgTools, restoreTarget, dedicatedSchema, redactor);
      }
      if (createdPrimarySchema && primaryTarget) {
        dropHarnessSchemaIfOwned(pgTools, primaryTarget, dedicatedSchema, redactor);
      }
    }
    if (!args.keepTemp) {
      safeRemoveDir(tempRoot);
    }
  };

  process.on('SIGINT', () => {
    void cleanupAll().finally(() => process.exit(130));
  });
  process.on('SIGTERM', () => {
    void cleanupAll().finally(() => process.exit(143));
  });

  const report = {
    startedAt: new Date().toISOString(),
    repoRoot,
    outDir,
    schema: dedicatedSchema,
    evidence,
    assertions: [],
    summary: null,
    status: 'FAIL',
  };

  try {
    // -------------------------------------------------------------------------
    // Stage 0: Preflight validation (fail-closed, zero 5432, zero public writes)
    // -------------------------------------------------------------------------
    if (!fs.existsSync(args.chromePath)) {
      throw new Error(`Chrome executable not found: ${args.chromePath}`);
    }
    const playwright = loadPlaywright(args.playwrightPath);
    const { chromium } = playwright;
    if (!chromium) {
      throw new Error(`Loaded Playwright module from "${args.playwrightPath}" does not export chromium.`);
    }

    primaryTarget = parseNpgsqlConnectionString(process.env[ENV_PG_PRIMARY_CONN] || '', ENV_PG_PRIMARY_CONN);
    restoreTarget = parseNpgsqlConnectionString(process.env[ENV_PG_RESTORE_CONN] || '', ENV_PG_RESTORE_CONN);
    registerPgSecrets(redactor, primaryTarget, restoreTarget);
    validateIsolatedPgTargets(primaryTarget, restoreTarget, dedicatedSchema);

    pgTools = resolvePgClientTools(args.pgBinDir);

    const primaryPing = runPsql(pgTools, primaryTarget, 'SELECT 1;', { redactor });
    if (!primaryPing.ok || primaryPing.stdout !== '1') {
      throw new Error(`Primary isolated PostgreSQL connectivity failed (exit=${primaryPing.status}): ${primaryPing.stderr || primaryPing.error}`);
    }
    const restorePing = runPsql(pgTools, restoreTarget, 'SELECT 1;', { redactor });
    if (!restorePing.ok || restorePing.stdout !== '1') {
      throw new Error(`Restore isolated PostgreSQL connectivity failed (exit=${restorePing.status}): ${restorePing.stderr || restorePing.error}`);
    }

    const primaryPublicBaseline = listSchemaTables(pgTools, primaryTarget, 'public', redactor);
    const restorePublicBaseline = listSchemaTables(pgTools, restoreTarget, 'public', redactor);

    if (schemaExists(pgTools, primaryTarget, dedicatedSchema, redactor)) {
      throw new Error(`Primary DB already contains dedicated schema "${dedicatedSchema}". Use a clean unique schema.`);
    }
    if (schemaExists(pgTools, restoreTarget, dedicatedSchema, redactor)) {
      throw new Error(`Restore DB already contains dedicated schema "${dedicatedSchema}". Use a clean unique schema.`);
    }

    const isolated = prepareIsolatedFixtureServer({
      repoRoot,
      tempRoot: path.join(tempRoot, 'isolated-server'),
    });

    recorder.assert(
      lane,
      'p6a-00-preflight-and-build',
      'Validated isolated loopback non-5432 PG primary/restore DBs, PG 18 client tools, Chrome/Playwright, and built isolated deterministic AI fixture server',
      true,
      `schema=${dedicatedSchema}, primaryPort=${primaryTarget.port}, restorePort=${restoreTarget.port}`,
    );

    // -------------------------------------------------------------------------
    // Stage 1: SQLite 3-browser gameplay, actual private clues, deterministic AI, 2 checkpoints
    // -------------------------------------------------------------------------
    const apiPort = await getFreePort('127.0.0.1');
    const vitePort = await getFreePort('127.0.0.1');
    const baseUrl = `http://127.0.0.1:${vitePort}`;
    const sqlitePath = path.join(tempRoot, 'sqlite-live', 'phase6a-campaign.sqlite');
    fs.mkdirSync(path.dirname(sqlitePath), { recursive: true });
    const auditLogPath = path.join(tempRoot, 'fixture-audit.jsonl');
    const fixtureEnv = {
      PHASE5C_FIXTURE_AUDIT_LOG: auditLogPath,
      PHASE5C_FIXTURE_DELAY_MS: String(args.fixtureDelayMs),
    };

    stepCtx.step = 'stage1-start-sqlite-kestrel-vite';
    kestrelProc = await startKestrelWithPersistence({
      name: 'kestrel-sqlite',
      dllPath: isolated.dllPath,
      cwd: isolated.dstApiDir,
      apiPort,
      persistenceEnv: buildSqlitePersistenceEnv(sqlitePath),
      extraEnv: fixtureEnv,
      registry,
    });
    viteProc = await startVite({ repoRoot, vitePort, apiPort, registry });

    browser = await chromium.launch({
      executablePath: args.chromePath,
      headless: !args.headed,
      args: ['--no-first-run', '--no-default-browser-check'],
    });

    const hostCtx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const aliceCtx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const bobCtx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    contexts.push(hostCtx, aliceCtx, bobCtx);

    const hostPage = await hostCtx.newPage();
    const alicePage = await aliceCtx.newPage();
    const bobPage = await bobCtx.newPage();
    const allPages = [hostPage, alicePage, bobPage];
    namedPages = [
      { label: 'p6a-host', page: hostPage },
      { label: 'p6a-alice', page: alicePage },
      { label: 'p6a-bob', page: bobPage },
    ];
    const trackers = [
      attachPageTrackers(hostPage, 'p6a-host', redactor),
      attachPageTrackers(alicePage, 'p6a-alice', redactor),
      attachPageTrackers(bobPage, 'p6a-bob', redactor),
    ];

    stepCtx.step = 'stage1-create-join-pin-sheets';
    stepCtx.actor = 'p6a-host';
    const room = await createRoomViaUi(hostPage, baseUrl, '房主顾明', 3, redactor, 'p6a-host');
    stepCtx.actor = 'p6a-alice';
    const aliceJoin = await joinRoomViaUi(alicePage, baseUrl, room.inviteCode, '调查员林晚', redactor, 'p6a-alice');
    stepCtx.actor = 'p6a-bob';
    const bobJoin = await joinRoomViaUi(bobPage, baseUrl, room.inviteCode, '调查员周衡', redactor, 'p6a-bob');

    const origProofs = {
      host: room.recoveryProof,
      alice: aliceJoin.recoveryProof,
      bob: bobJoin.recoveryProof,
    };

    stepCtx.actor = 'all';
    await waitForRoomRosterSynced(namedPages, 3);

    const aliceHasSelectBtn = (await alicePage.locator(`[data-testid="scenario-select-btn-${SCENARIO_ID}-v${SCENARIO_VERSION}"]`).count()) > 0;
    const aliceReadonlyNote = await alicePage.locator('[data-testid="scenario-member-readonly-note"]').isVisible();
    stepCtx.actor = 'p6a-host';
    await pinBuiltInScenario(hostPage, [alicePage, bobPage]);
    const preGameSecretsFree = (
      await Promise.all(allPages.map((p) => checkDomFreeOfMarkers(p, [...KEEPER_ONLY_SECRETS, ...ALL_DISCOVERABLE_CLUE_MARKERS])))
    ).every(Boolean);

    stepCtx.actor = 'all';
    await toggleReadyAndSyncAll(lane, 'stage1-ready-sync', namedPages, redactor);

    const bgHost = 'PRIVATE_BG_HOST_6A1 仅档案员自知';
    const bgAlice = 'PRIVATE_BG_ALICE_6A2 仅记者自知';
    const bgBob = 'PRIVATE_BG_BOB_6A3 仅技师自知';
    redactor.register(bgHost);
    redactor.register(bgAlice);
    redactor.register(bgBob);

    stepCtx.actor = 'p6a-host';
    await submitValidCharacterSheet(hostPage, '档案员沈砚', bgHost, { actorLabel: 'p6a-host' });
    stepCtx.actor = 'p6a-alice';
    await submitValidCharacterSheet(alicePage, '记者苏禾', bgAlice, { actorLabel: 'p6a-alice' });
    stepCtx.actor = 'p6a-bob';
    await submitValidCharacterSheet(bobPage, '技师陆衡', bgBob, { actorLabel: 'p6a-bob' });

    stepCtx.actor = 'p6a-host';
    const [refreshSheetsRes] = await Promise.all([
      hostPage.waitForResponse(
        (res) => res.url().endsWith('/game/characters') && res.request().method() === 'GET',
        { timeout: 15_000 },
      ),
      hostPage.locator('[data-testid="refresh-character-sheets"]').click(),
    ]);
    if (!refreshSheetsRes.ok()) {
      throw new Error(`GET /game/characters failed with HTTP ${refreshSheetsRes.status()}`);
    }
    await waitForText(hostPage.locator('[data-testid="character-prepared-count"]'), '已提交 3 / 3', 15_000);
    const [initRes] = await Promise.all([
      hostPage.waitForResponse(
        (res) => res.url().endsWith('/game/initialize-from-sheets') && res.request().method() === 'POST',
        { timeout: 15_000 },
      ),
      hostPage.locator('[data-testid="initialize-from-sheets"]').click(),
    ]);
    if (!initRes.ok()) {
      throw new Error(`POST /game/initialize-from-sheets failed with HTTP ${initRes.status()}`);
    }
    const initGame = await initRes.json();
    stepCtx.actor = 'all';
    await waitForNarrativeSynced(namedPages, {
      expectedGameRevision: initGame.revision,
      expectedBatchState: '空闲',
      expectedSceneTitle: '钟楼门厅',
    });

    recorder.assert(
      lane,
      'p6a-01-sqlite-setup-and-pin',
      '3 isolated contexts create/join, pin clocktower-bell-case v1 with readonly non-host, submit valid sheets, and initialize game on SQLite',
      !aliceHasSelectBtn && aliceReadonlyNote && preGameSecretsFree,
    );

    // Stage 1b: Actual private clues + deterministic AI Round 1 + Checkpoint #1 + Travel + Round 2
    stepCtx.step = 'stage1-private-clues-and-ai';
    const invState = {
      host: { hasAttempt: false, lastActionId: null, lastPassed: null, clues: [] },
      alice: { hasAttempt: false, lastActionId: null, lastPassed: null, clues: [] },
      bob: { hasAttempt: false, lastActionId: null, lastPassed: null, clues: [] },
    };

    stepCtx.actor = 'p6a-alice';
    recordInvestigationState(invState.alice, await attemptScenarioInvestigation(alicePage, 'inspect-logbook', namedPages, 'p6a-alice'));
    if (invState.alice.clues.length === 0) {
      recordInvestigationState(invState.alice, await attemptScenarioInvestigation(alicePage, 'question-lin', namedPages, 'p6a-alice'));
    }
    if (invState.alice.clues.length === 0) {
      stepCtx.actor = 'p6a-host';
      recordInvestigationState(invState.host, await attemptScenarioInvestigation(hostPage, 'inspect-logbook', namedPages, 'p6a-host'));
    }

    stepCtx.actor = 'p6a-host';
    await saveSyntheticAiConfig(hostPage, SYNTHETIC_FIXTURE_KEY, 'p6a-host');
    const nonHostHasAiCard = (await alicePage.locator('.ai-card').count()) > 0 || (await bobPage.locator('.ai-card').count()) > 0;

    await declarePublicAction(hostPage, '在钟楼门厅查看柜台与值班台灯的陈设。', { useCtrlEnter: true, actorLabel: 'p6a-host' });
    stepCtx.actor = 'p6a-alice';
    await declarePublicAction(alicePage, '贴近西侧通往电报室的木门留意动静。', { actorLabel: 'p6a-alice' });

    stepCtx.actor = 'all';
    const r1 = await generateDeterministicNarrativeRound({
      hostPage,
      allPages,
      expectedSequence: 1,
      expectedDeclarationsCount: 2,
      actorLabel: 'p6a-host',
    });

    // Save Checkpoint #1 (revision 1) so SQLite retains multi-revision history across migration.
    stepCtx.actor = 'p6a-host';
    const cp1 = await saveCheckpointViaUi(hostPage, { refreshFirst: false, expectedRevision: 1, actorLabel: 'p6a-host' });
    const campaignId = cp1.campaignId;

    // Travel to telegraph-room
    await travelScenarioExit(hostPage, 'foyer-to-telegraph', '一楼电报室', namedPages, 'p6a-host');

    // Ensure at least 1 actual private clue is discovered on the server (Bob always remains at 0 clues).
    if (invState.alice.clues.length + invState.host.clues.length === 0) {
      stepCtx.actor = 'p6a-alice';
      recordInvestigationState(invState.alice, await attemptScenarioInvestigation(alicePage, 'decode-tape', namedPages, 'p6a-alice'));
    }
    if (invState.alice.clues.length + invState.host.clues.length === 0) {
      stepCtx.actor = 'p6a-host';
      recordInvestigationState(invState.host, await attemptScenarioInvestigation(hostPage, 'decode-tape', namedPages, 'p6a-host'));
    }
    const totalDiscoveredPrivateClues = invState.alice.clues.length + invState.host.clues.length;

    // Round 2 in telegraph-room
    stepCtx.actor = 'p6a-host';
    await declarePublicAction(hostPage, '检查发报机长桌与沿穿线管上行的铜线。', { actorLabel: 'p6a-host' });
    stepCtx.actor = 'p6a-bob';
    await declarePublicAction(bobPage, '在电报室门口警戒并观察走廊动静。', { actorLabel: 'p6a-bob' });

    stepCtx.actor = 'all';
    const r2 = await generateDeterministicNarrativeRound({
      hostPage,
      allPages,
      expectedSequence: 2,
      expectedDeclarationsCount: 2,
      actorLabel: 'p6a-host',
    });

    const stage1SecretMarkers = [SYNTHETIC_FIXTURE_KEY, origProofs.host, origProofs.alice, origProofs.bob].filter(Boolean);
    const stage1Privacy = await auditAllThreePlayers({
      hostPage,
      alicePage,
      bobPage,
      roomId: room.roomId,
      invState,
      bgHost,
      bgAlice,
      bgBob,
      runtimeSecretMarkers: stage1SecretMarkers,
    });

    const auditStage1 = readAuditLog(auditLogPath);
    const stage1AuditClean =
      auditStage1.length >= 2
      && auditStage1.every((e) =>
        e.systemAndUserOnly === true
        && e.allActorAliasesOnly === true
        && e.credentialEchoFree === true
        && e.forbiddenPrivateMarkerFree === true)
      && auditStage1[0].publicSceneId === 'tower-foyer'
      && auditStage1[1].publicSceneId === 'telegraph-room'
      && Array.isArray(auditStage1[1].recentNarrativeSequences)
      && auditStage1[1].recentNarrativeSequences.join(',') === '1';

    recorder.assert(
      lane,
      'p6a-02-sqlite-private-clues-and-ai',
      'Actual private clues discovered with strict owner-only isolation, deterministic AI Round 1 & 2 synced across 3 browsers, zero leaks',
      !nonHostHasAiCard
        && r1.synced
        && r2.synced
        && totalDiscoveredPrivateClues >= 1
        && invState.bob.clues.length === 0
        && stage1Privacy.allOk
        && stage1AuditClean,
      `totalClues=${totalDiscoveredPrivateClues}, aliceClues=${invState.alice.clues.length}, hostClues=${invState.host.clues.length}, bobClues=${invState.bob.clues.length}, auditClean=${stage1AuditClean}, privacy=${formatViewerAuditDetails(stage1Privacy.audits)}`,
    );

    // Stage 1c: Save Checkpoint #2, cleanly stop SQLite Kestrel, verify zero sidecars & produce offline backup
    stepCtx.step = 'stage1-checkpoint2-and-offline-backup';
    stepCtx.actor = 'p6a-host';
    const cp2 = await saveCheckpointViaUi(hostPage, { refreshFirst: false, expectedRevision: 2, actorLabel: 'p6a-host' });
    const round2Texts = r2.snapshots[0].items.map((item) => item.text);

    stepCtx.actor = 'runner';
    await registry.stopProcess(kestrelProc);
    kestrelProc = null;

    const offlineBackupDir = path.join(tempRoot, 'offline-sqlite-backup');
    const offlineBackup = await createVerifiedOfflineSqliteBackup(sqlitePath, offlineBackupDir);
    evidence.sqliteOfflineBackup = {
      sizeBytes: offlineBackup.sizeBytes,
      sha256: offlineBackup.sha256,
      checkpointRevision: cp2.checkpointRevision,
    };

    recorder.assert(
      lane,
      'p6a-03-sqlite-checkpoint-and-offline-backup',
      'Saved multi-revision SQLite checkpoints (rev 1 & 2), stopped Kestrel cleanly with zero sidecars, and produced verified offline SQLite backup copy',
      cp2.campaignId === campaignId && cp2.checkpointRevision === 2 && offlineBackup.sizeBytes > 0 && SHA256_HEX_PATTERN.test(offlineBackup.sha256),
      `rev=${cp2.checkpointRevision}, backupBytes=${offlineBackup.sizeBytes}`,
    );

    // -------------------------------------------------------------------------
    // Stage 2: SQLite -> PostgreSQL Migration CLI (Negative + Positive)
    // -------------------------------------------------------------------------
    stepCtx.step = 'stage2-cli-negative-and-positive';
    stepCtx.actor = 'runner';
    createDedicatedSchema(pgTools, primaryTarget, dedicatedSchema, redactor);
    createdPrimarySchema = true;

    const primaryPgEnv = buildPostgresPersistenceEnv(primaryTarget, dedicatedSchema);

    // Negative 1: CLI credential argument rejected without echoing secret
    const negCliCred = runMigrationCli({
      repoRoot,
      cliArgs: ['--source-backup', offlineBackup.backupPath, '--dry-run', '--connection-string', `Host=127.0.0.1;Password=${DUMMY_CLI_SECRET}`],
      persistenceEnv: primaryPgEnv,
      redactor,
    });
    const negCliNoEcho = !negCliCred.rawStdout.includes(DUMMY_CLI_SECRET) && !negCliCred.rawStderr.includes(DUMMY_CLI_SECRET);

    // Negative 2: public schema rejected fail-closed
    const negPublicSchema = runMigrationCli({
      repoRoot,
      cliArgs: ['--source-backup', offlineBackup.backupPath, '--dry-run'],
      persistenceEnv: buildPostgresPersistenceEnv(primaryTarget, 'public', 30, { stripSearchPath: true }),
      redactor,
    });

    // Negative 3: mixed SQLite + PostgreSQL config rejected fail-closed
    const negMixedConfig = runMigrationCli({
      repoRoot,
      cliArgs: ['--source-backup', offlineBackup.backupPath, '--dry-run'],
      persistenceEnv: {
        ...primaryPgEnv,
        CampaignPersistence__DatabasePath: offlineBackup.backupPath,
      },
      redactor,
    });

    recorder.assert(
      lane,
      'p6a-04-cli-neg-credentials-and-unsafe-schema',
      'Migration CLI rejects CLI credential args without echo, unsafe public schema, and mixed SQLite/PG config (exit 2)',
      negCliCred.exitCode === 2
        && negCliCred.json?.errorCode === 'migration_invalid_arguments'
        && negCliNoEcho
        && negPublicSchema.exitCode === 2
        && negPublicSchema.json?.errorCode === 'migration_target_schema_unsafe'
        && negPublicSchema.json?.committed === false
        && negMixedConfig.exitCode === 2
        && negMixedConfig.json?.errorCode === 'migration_invalid_configuration'
        && negMixedConfig.json?.committed === false,
      `cliCredExit=${negCliCred.exitCode}/${negCliCred.json?.errorCode}, noEcho=${negCliNoEcho}, publicExit=${negPublicSchema.exitCode}/${negPublicSchema.json?.errorCode}, mixedExit=${negMixedConfig.exitCode}/${negMixedConfig.json?.errorCode}`,
    );

    // Negative 4: source with active -wal sidecar rejected
    const negSidecarDir = path.join(tempRoot, 'neg-sidecar');
    fs.mkdirSync(negSidecarDir, { recursive: true });
    const sidecarCopyPath = path.join(negSidecarDir, 'with-sidecar.sqlite');
    fs.copyFileSync(offlineBackup.backupPath, sidecarCopyPath);
    fs.writeFileSync(`${sidecarCopyPath}-wal`, Buffer.from('synthetic-wal-sidecar', 'utf8'));
    const negSidecar = runMigrationCli({
      repoRoot,
      cliArgs: ['--source-backup', sidecarCopyPath, '--dry-run'],
      persistenceEnv: primaryPgEnv,
      redactor,
    });

    // Negative 5: corrupted SQLite backup rejected
    const negCorruptDir = path.join(tempRoot, 'neg-corrupt');
    fs.mkdirSync(negCorruptDir, { recursive: true });
    const corruptPath = path.join(negCorruptDir, 'corrupted.sqlite');
    fs.writeFileSync(corruptPath, Buffer.from('THIS-IS-NOT-A-SQLITE-DATABASE-FILE', 'utf8'));
    const negCorrupt = runMigrationCli({
      repoRoot,
      cliArgs: ['--source-backup', corruptPath, '--dry-run'],
      persistenceEnv: primaryPgEnv,
      redactor,
    });

    const tablesAfterNeg = listSchemaTables(pgTools, primaryTarget, dedicatedSchema, redactor);
    recorder.assert(
      lane,
      'p6a-05-cli-neg-sidecar-and-corrupted-source',
      'Migration CLI rejects SQLite source with -wal sidecar and corrupted backup while leaving target schema untouched (0 tables)',
      negSidecar.exitCode === 1
        && negSidecar.json?.errorCode === 'migration_source_not_offline_backup'
        && negSidecar.json?.committed === false
        && negCorrupt.exitCode === 1
        && negCorrupt.json?.errorCode === 'migration_source_corrupted'
        && negCorrupt.json?.committed === false
        && tablesAfterNeg.length === 0,
      `sidecar=${negSidecar.exitCode}/${negSidecar.json?.errorCode}, corrupt=${negCorrupt.exitCode}/${negCorrupt.json?.errorCode}, targetTables=${tablesAfterNeg.length}`,
    );

    // Positive CLI: --dry-run -> --apply -> --verify-only
    const dryRunRes = runMigrationCli({
      repoRoot,
      cliArgs: ['--source-backup', offlineBackup.backupPath, '--dry-run'],
      persistenceEnv: primaryPgEnv,
      redactor,
    });
    const tablesAfterDryRun = listSchemaTables(pgTools, primaryTarget, dedicatedSchema, redactor);

    const applyRes = runMigrationCli({
      repoRoot,
      cliArgs: ['--source-backup', offlineBackup.backupPath, '--apply'],
      persistenceEnv: primaryPgEnv,
      redactor,
    });

    const verifyOnlyRes = runMigrationCli({
      repoRoot,
      cliArgs: ['--source-backup', offlineBackup.backupPath, '--verify-only'],
      persistenceEnv: primaryPgEnv,
      redactor,
    });

    const backupShaAfterCli = sha256File(offlineBackup.backupPath);
    const backupDirAfterCli = fs.readdirSync(offlineBackupDir).sort();
    const sourceUnchangedVerified =
      backupShaAfterCli === offlineBackup.sha256
      && sameOrderedList(backupDirAfterCli, offlineBackup.dirEntries);

    // Verify raw CLI outputs never leak secrets, proofs, private backgrounds, or clue text.
    const combinedCliRaw = [
      dryRunRes.rawStdout, dryRunRes.rawStderr,
      applyRes.rawStdout, applyRes.rawStderr,
      verifyOnlyRes.rawStdout, verifyOnlyRes.rawStderr,
    ].join('\n');
    const cliForbiddenLeaks = [
      primaryTarget.rawConnectionString,
      primaryTarget.password,
      SYNTHETIC_FIXTURE_KEY,
      origProofs.host,
      origProofs.alice,
      origProofs.bob,
      bgHost,
      bgAlice,
      bgBob,
      ...KEEPER_ONLY_SECRETS,
      ...ALL_DISCOVERABLE_CLUE_MARKERS,
    ].filter((s) => typeof s === 'string' && s.length > 0);
    const cliOutputsSecretFree = cliForbiddenLeaks.every((secret) => !combinedCliRaw.includes(secret));

    const manifestHash = dryRunRes.json?.sourceManifestSha256 || '';
    const cliPositiveOk =
      dryRunRes.exitCode === 0
      && dryRunRes.json?.success === true
      && dryRunRes.json?.committed === false
      && dryRunRes.json?.commitState === 'not_attempted'
      && dryRunRes.json?.targetSchema === dedicatedSchema
      && dryRunRes.json?.targetSchemaState === 'empty_uninitialized'
      && dryRunRes.json?.sourceCampaignCount === 1
      && dryRunRes.json?.sourceRevisionCount === 2
      && SHA256_HEX_PATTERN.test(manifestHash)
      && tablesAfterDryRun.length === 0
      && applyRes.exitCode === 0
      && applyRes.json?.success === true
      && applyRes.json?.committed === true
      && applyRes.json?.commitState === 'committed'
      && applyRes.json?.verificationPassed === true
      && applyRes.json?.sourceUnchanged === true
      && applyRes.json?.targetCampaignCount === 1
      && applyRes.json?.targetRevisionCount === 2
      && applyRes.json?.targetManifestSha256 === manifestHash
      && verifyOnlyRes.exitCode === 0
      && verifyOnlyRes.json?.success === true
      && verifyOnlyRes.json?.committed === false
      && verifyOnlyRes.json?.verificationPassed === true
      && verifyOnlyRes.json?.targetManifestSha256 === manifestHash
      && sourceUnchangedVerified
      && cliOutputsSecretFree;

    evidence.migrationCli = {
      invocationMode: applyRes.invocationMode,
      sourceCampaignCount: applyRes.json?.sourceCampaignCount ?? null,
      sourceRevisionCount: applyRes.json?.sourceRevisionCount ?? null,
      targetCampaignCount: applyRes.json?.targetCampaignCount ?? null,
      targetRevisionCount: applyRes.json?.targetRevisionCount ?? null,
      manifestSha256: manifestHash,
      sourceUnchangedVerified,
      cliOutputsSecretFree,
    };

    recorder.assert(
      lane,
      'p6a-06-cli-dry-run-apply-verify',
      'Migration CLI --dry-run (0 writes), --apply (atomic + read-back verified), and --verify-only succeed with identical manifest SHA-256, unchanged backup, and sanitized output',
      cliPositiveOk,
      `dryRun=${dryRunRes.exitCode}, apply=${applyRes.exitCode}, verify=${verifyOnlyRes.exitCode}, campaigns=${applyRes.json?.targetCampaignCount}, revisions=${applyRes.json?.targetRevisionCount}, sourceUnchanged=${sourceUnchangedVerified}, secretFree=${cliOutputsSecretFree}`,
    );

    // Negative 6: Re-running --apply on populated target fails closed without deleting data
    const negReapply = runMigrationCli({
      repoRoot,
      cliArgs: ['--source-backup', offlineBackup.backupPath, '--apply'],
      persistenceEnv: primaryPgEnv,
      redactor,
    });
    const verifyAfterReapply = runMigrationCli({
      repoRoot,
      cliArgs: ['--source-backup', offlineBackup.backupPath, '--verify-only'],
      persistenceEnv: primaryPgEnv,
      redactor,
    });
    recorder.assert(
      lane,
      'p6a-07-cli-neg-target-not-empty',
      'Re-running --apply against populated target schema fails closed (migration_target_not_empty) without modifying or deleting migrated data',
      negReapply.exitCode === 1
        && negReapply.json?.errorCode === 'migration_target_not_empty'
        && negReapply.json?.committed === false
        && negReapply.json?.commitState === 'not_attempted'
        && verifyAfterReapply.exitCode === 0
        && verifyAfterReapply.json?.verificationPassed === true,
      `reapplyExit=${negReapply.exitCode}/${negReapply.json?.errorCode}, postVerify=${verifyAfterReapply.exitCode}`,
    );

    // -------------------------------------------------------------------------
    // Stage 3: Cutover Kestrel to Primary PG, UI recovery (neg + pos), isolation, Round 3 + Checkpoint
    // -------------------------------------------------------------------------
    stepCtx.step = 'stage3-start-primary-pg-kestrel';
    stepCtx.actor = 'runner';
    kestrelProc = await startKestrelWithPersistence({
      name: 'kestrel-pg-primary',
      dllPath: isolated.dllPath,
      cwd: isolated.dstApiDir,
      apiPort,
      persistenceEnv: primaryPgEnv,
      extraEnv: fixtureEnv,
      registry,
    });

    for (const p of allPages) {
      await p.reload({ waitUntil: 'domcontentloaded' });
      await p.locator('[data-testid="resume-campaign-form"]').waitFor({ state: 'visible', timeout: 15_000 });
    }

    // Negative UI recovery cases: member before host + invalid proof
    stepCtx.step = 'stage3-neg-recovery';
    stepCtx.actor = 'p6a-alice';
    const negMemberBeforeHost = await attemptRejectedResumeViaUi(alicePage, {
      campaignId,
      role: 'player',
      proof: origProofs.alice,
      expectedServerCodes: ['checkpoint_host_must_resume'],
      expectedUiSubstring: '请先等待房主',
      actorLabel: 'p6a-alice',
    });

    stepCtx.actor = 'p6a-host';
    const invalidHostProof = mutateHexProofLastChar(origProofs.host);
    redactor.register(invalidHostProof);
    const negInvalidProof = await attemptRejectedResumeViaUi(hostPage, {
      campaignId,
      role: 'host',
      proof: invalidHostProof,
      expectedServerCodes: ['checkpoint_recovery_proof_rejected'],
      expectedUiSubstring: '恢复凭证无效',
      actorLabel: 'p6a-host',
    });

    recorder.assert(
      lane,
      'p6a-08-pg-neg-invalid-and-order-recovery',
      'PG cutover rejects member resume before host (checkpoint_host_must_resume) and rejects wrong recovery proof (checkpoint_recovery_proof_rejected) in UI',
      negMemberBeforeHost.allOk && negInvalidProof.allOk,
      `memberFirst=${negMemberBeforeHost.status}/${negMemberBeforeHost.serverCode}, invalidProof=${negInvalidProof.status}/${negInvalidProof.serverCode}`,
    );

    // Positive UI recovery using ORIGINAL SQLite recovery proofs
    stepCtx.step = 'stage3-pg-resume-all';
    stepCtx.actor = 'p6a-host';
    const pgHostResume = await resumeViaUi(hostPage, {
      campaignId,
      roomId: room.roomId,
      role: 'host',
      proof: origProofs.host,
      expectedSceneTitle: '一楼电报室',
      expectedSequence: 2,
      actorLabel: 'p6a-host',
      redactor,
    });
    stepCtx.actor = 'p6a-alice';
    const pgAliceResume = await resumeViaUi(alicePage, {
      campaignId,
      roomId: room.roomId,
      role: 'player',
      proof: origProofs.alice,
      expectedSceneTitle: '一楼电报室',
      expectedSequence: 2,
      actorLabel: 'p6a-alice',
      redactor,
    });
    stepCtx.actor = 'p6a-bob';
    const pgBobResume = await resumeViaUi(bobPage, {
      campaignId,
      roomId: room.roomId,
      role: 'player',
      proof: origProofs.bob,
      expectedSceneTitle: '一楼电报室',
      expectedSequence: 2,
      actorLabel: 'p6a-bob',
      redactor,
    });

    const pgProofs = {
      host: pgHostResume.newRecoveryProof,
      alice: pgAliceResume.newRecoveryProof,
      bob: pgBobResume.newRecoveryProof,
    };

    // Negative replay check: old Alice proof must now be rejected after rotation
    const oldAliceReplay = await probeResumeApiFromPage(alicePage, campaignId, origProofs.alice);
    const oldProofRejected = oldAliceReplay.status >= 400 && oldAliceReplay.code === 'checkpoint_recovery_proof_rejected';

    stepCtx.actor = 'all';
    await waitForRoomRosterSynced(namedPages, 3);
    await waitForNarrativeSynced(namedPages, {
      expectedBatchState: '空闲',
      expectedSceneTitle: '一楼电报室',
    });

    const pgCredCleared = (await hostPage.locator('.ai-card .credential-state strong').innerText()).includes('未配置');
    const pgNonHostNoAiCard = (await alicePage.locator('.ai-card').count()) === 0 && (await bobPage.locator('.ai-card').count()) === 0;
    const pgSnapshotsAfterResume = await Promise.all(allPages.map(readTimelineSnapshot));
    const pgHistoryIntact = pgSnapshotsAfterResume.every((s) =>
      s.seqBadge.includes('序号 2')
      && s.items.length === 2
      && s.items[0].text === round2Texts[0]
      && s.items[1].text === round2Texts[1]);

    const stage3SecretMarkers = [
      SYNTHETIC_FIXTURE_KEY,
      origProofs.host, origProofs.alice, origProofs.bob,
      pgProofs.host, pgProofs.alice, pgProofs.bob,
    ].filter(Boolean);
    const pgResumePrivacy = await auditAllThreePlayers({
      hostPage,
      alicePage,
      bobPage,
      roomId: room.roomId,
      invState,
      bgHost,
      bgAlice,
      bgBob,
      runtimeSecretMarkers: stage3SecretMarkers,
    });

    recorder.assert(
      lane,
      'p6a-09-pg-resume-and-isolation',
      'After PG cutover, Host/Alice/Bob recover via UI with original SQLite proofs, rotate proofs (old proof rejected), omit stored AI credentials, preserve scene/history & private clue isolation',
      pgHostResume.allOk
        && pgAliceResume.allOk
        && pgBobResume.allOk
        && oldProofRejected
        && pgCredCleared
        && pgNonHostNoAiCard
        && pgHistoryIntact
        && pgResumePrivacy.allOk,
      `rotatedAll=${pgHostResume.allOk && pgAliceResume.allOk && pgBobResume.allOk}, oldProofRejected=${oldProofRejected}, credCleared=${pgCredCleared}, historyIntact=${pgHistoryIntact}, privacy=${formatViewerAuditDetails(pgResumePrivacy.audits)}`,
    );

    // Continue game on Primary PG: Round 3 + Save new checkpoint (rev 6 after 3 resume rotations)
    stepCtx.step = 'stage3-round3-and-pg-checkpoint';
    stepCtx.actor = 'p6a-host';
    await saveSyntheticAiConfig(hostPage, SYNTHETIC_FIXTURE_KEY, 'p6a-host');
    stepCtx.actor = 'p6a-alice';
    await declarePublicAction(alicePage, '在电报室整理发报记录并对照钟楼检修路线。', { actorLabel: 'p6a-alice' });

    stepCtx.actor = 'all';
    const r3 = await generateDeterministicNarrativeRound({
      hostPage,
      allPages,
      expectedSequence: 3,
      expectedDeclarationsCount: 1,
      actorLabel: 'p6a-host',
    });
    const round3Texts = r3.snapshots[0].items.map((item) => item.text);

    const auditAfterR3 = readAuditLog(auditLogPath);
    const r3Audit = auditAfterR3[auditAfterR3.length - 1];
    const r3AuditOk =
      Boolean(r3Audit)
      && r3Audit.outcome === 'succeeded'
      && r3Audit.publicSceneId === 'telegraph-room'
      && r3Audit.recentNarrativeCount === 2
      && Array.isArray(r3Audit.recentNarrativeSequences)
      && r3Audit.recentNarrativeSequences.join(',') === '1,2'
      && r3Audit.forbiddenPrivateMarkerFree === true
      && r3Audit.credentialEchoFree === true;

    // Host must refresh checkpoint panel because Alice & Bob resumes advanced checkpoint_revision (2 -> 3 -> 4 -> 5).
    stepCtx.actor = 'p6a-host';
    const cpPrimary = await saveCheckpointViaUi(hostPage, {
      refreshFirst: true,
      expectedRevision: 6,
      actorLabel: 'p6a-host',
    });

    const primaryPgState = inspectPgCheckpointSchema(pgTools, primaryTarget, dedicatedSchema, redactor);
    const primaryPgDbOk =
      sameOrderedList(primaryPgState.tables, REQUIRED_CHECKPOINT_TABLES)
      && primaryPgState.schemaVersion === 1
      && primaryPgState.latestRows.length === 1
      && primaryPgState.latestRows[0].campaignId === campaignId
      && primaryPgState.latestRows[0].checkpointRevision === 6
      && primaryPgState.revisionRows.length === 6;

    evidence.primaryPgAfterRound3 = {
      checkpointRevision: cpPrimary.checkpointRevision,
      latestRowCount: primaryPgState.latestRows.length,
      revisionRowCount: primaryPgState.revisionRows.length,
      payloadSha256: primaryPgState.latestRows[0]?.payloadSha256 || null,
    };

    recorder.assert(
      lane,
      'p6a-10-pg-continue-round3-and-checkpoint',
      'Post-cutover Round 3 feeds restored [1, 2] history to AI, syncs 序号 3, and saves new checkpoint (rev 6) directly to Primary PG',
      r3.synced && r3AuditOk && cpPrimary.checkpointRevision === 6 && primaryPgDbOk,
      `r3Synced=${r3.synced}, r3AuditOk=${r3AuditOk}, savedRev=${cpPrimary.checkpointRevision}, pgRevisions=${primaryPgState.revisionRows.length}`,
    );

    await captureSafeScreenshot(hostPage, path.join(outDir, 'screenshots', 'p6a-01-pg-round3-checkpoint.png'));

    // -------------------------------------------------------------------------
    // Stage 4: Real pg_dump -> pg_restore into Second Isolated Fresh DB + Restart/Recovery/Continue
    // -------------------------------------------------------------------------
    stepCtx.step = 'stage4-pg-dump-and-restore';
    stepCtx.actor = 'runner';
    await registry.stopProcess(kestrelProc);
    kestrelProc = null;

    createdRestoreSchema = true;
    const backupRestoreEvidence = runPgBackupRestoreVerification({
      tools: pgTools,
      primaryTarget,
      restoreTarget,
      schema: dedicatedSchema,
      workDir: path.join(tempRoot, 'pg-dump-restore'),
      recorder,
      redactor,
      lane,
      primaryPublicBefore: primaryPublicBaseline,
      restorePublicBefore: restorePublicBaseline,
    });
    evidence.backupRestore = backupRestoreEvidence;

    // Start Kestrel against RESTORED Second PostgreSQL DB
    stepCtx.step = 'stage4-start-restored-pg-kestrel';
    const restorePgEnv = buildPostgresPersistenceEnv(restoreTarget, dedicatedSchema);
    kestrelProc = await startKestrelWithPersistence({
      name: 'kestrel-pg-restored',
      dllPath: isolated.dllPath,
      cwd: isolated.dstApiDir,
      apiPort,
      persistenceEnv: restorePgEnv,
      extraEnv: fixtureEnv,
      registry,
    });

    for (const p of allPages) {
      await p.reload({ waitUntil: 'domcontentloaded' });
      await p.locator('[data-testid="resume-campaign-form"]').waitFor({ state: 'visible', timeout: 15_000 });
    }

    // Negative check: pre-migration original Host proof must be rejected on restored DB
    stepCtx.step = 'stage4-restored-pg-resume-and-continue';
    stepCtx.actor = 'p6a-host';
    const negStalePreMigHostProof = await attemptRejectedResumeViaUi(hostPage, {
      campaignId,
      role: 'host',
      proof: origProofs.host,
      expectedServerCodes: ['checkpoint_recovery_proof_rejected'],
      expectedUiSubstring: '恢复凭证无效',
      actorLabel: 'p6a-host',
    });

    // Resume Host, Alice, Bob with rotated Primary PG proofs (pgProofs)
    const restHostResume = await resumeViaUi(hostPage, {
      campaignId,
      roomId: room.roomId,
      role: 'host',
      proof: pgProofs.host,
      expectedSceneTitle: '一楼电报室',
      expectedSequence: 3,
      actorLabel: 'p6a-host',
      redactor,
    });
    stepCtx.actor = 'p6a-alice';
    const restAliceResume = await resumeViaUi(alicePage, {
      campaignId,
      roomId: room.roomId,
      role: 'player',
      proof: pgProofs.alice,
      expectedSceneTitle: '一楼电报室',
      expectedSequence: 3,
      actorLabel: 'p6a-alice',
      redactor,
    });
    stepCtx.actor = 'p6a-bob';
    const restBobResume = await resumeViaUi(bobPage, {
      campaignId,
      roomId: room.roomId,
      role: 'player',
      proof: pgProofs.bob,
      expectedSceneTitle: '一楼电报室',
      expectedSequence: 3,
      actorLabel: 'p6a-bob',
      redactor,
    });

    const restoredProofs = {
      host: restHostResume.newRecoveryProof,
      alice: restAliceResume.newRecoveryProof,
      bob: restBobResume.newRecoveryProof,
    };

    stepCtx.actor = 'all';
    await waitForRoomRosterSynced(namedPages, 3);
    await waitForNarrativeSynced(namedPages, {
      expectedBatchState: '空闲',
      expectedSceneTitle: '一楼电报室',
    });

    const restCredCleared = (await hostPage.locator('.ai-card .credential-state strong').innerText()).includes('未配置');
    const restSnapshotsAfterResume = await Promise.all(allPages.map(readTimelineSnapshot));
    const restHistoryIntact = restSnapshotsAfterResume.every((s) =>
      s.seqBadge.includes('序号 3')
      && s.items.length === 3
      && s.items[0].text === round3Texts[0]
      && s.items[1].text === round3Texts[1]
      && s.items[2].text === round3Texts[2]);

    // Continue Round 4 on Restored PG DB + Save Checkpoint #10
    stepCtx.actor = 'p6a-host';
    await saveSyntheticAiConfig(hostPage, SYNTHETIC_FIXTURE_KEY, 'p6a-host');
    stepCtx.actor = 'p6a-bob';
    await declarePublicAction(bobPage, '核对电报室墙角的穿线管走向并准备前往楼梯。', { actorLabel: 'p6a-bob' });

    stepCtx.actor = 'all';
    const r4 = await generateDeterministicNarrativeRound({
      hostPage,
      allPages,
      expectedSequence: 4,
      expectedDeclarationsCount: 1,
      actorLabel: 'p6a-host',
    });

    const auditAfterR4 = readAuditLog(auditLogPath);
    const r4Audit = auditAfterR4[auditAfterR4.length - 1];
    const r4AuditOk =
      Boolean(r4Audit)
      && r4Audit.outcome === 'succeeded'
      && r4Audit.publicSceneId === 'telegraph-room'
      && r4Audit.recentNarrativeCount === 3
      && Array.isArray(r4Audit.recentNarrativeSequences)
      && r4Audit.recentNarrativeSequences.join(',') === '1,2,3'
      && r4Audit.forbiddenPrivateMarkerFree === true
      && r4Audit.credentialEchoFree === true;

    // 3 resumes advanced rev 6 -> 7 -> 8 -> 9; refresh + save advances to rev 10.
    stepCtx.actor = 'p6a-host';
    const cpRestored = await saveCheckpointViaUi(hostPage, {
      refreshFirst: true,
      expectedRevision: 10,
      actorLabel: 'p6a-host',
    });

    const restoredPgState = inspectPgCheckpointSchema(pgTools, restoreTarget, dedicatedSchema, redactor);
    const primaryPgIsolationCheck = inspectPgCheckpointSchema(pgTools, primaryTarget, dedicatedSchema, redactor);
    const restoredDbOk =
      restoredPgState.latestRows.length === 1
      && restoredPgState.latestRows[0].checkpointRevision === 10
      && restoredPgState.revisionRows.length === 8
      && primaryPgIsolationCheck.latestRows.length === 1
      && primaryPgIsolationCheck.latestRows[0].checkpointRevision === 6
      && primaryPgIsolationCheck.revisionRows.length === 6;

    evidence.restoredPgAfterRound4 = {
      checkpointRevision: cpRestored.checkpointRevision,
      restoredRevisionRowCount: restoredPgState.revisionRows.length,
      primaryStillAtRevision: primaryPgIsolationCheck.latestRows[0]?.checkpointRevision ?? null,
    };

    recorder.assert(
      lane,
      'p6a-13-restored-pg-resume-and-continue',
      'Restored second PG DB rejects pre-migration proof, recovers all 3 players with rotated PG proofs, advances Round 4 with [1, 2, 3] history, saves rev 10 while Primary DB stays isolated at rev 6',
      negStalePreMigHostProof.allOk
        && restHostResume.allOk
        && restAliceResume.allOk
        && restBobResume.allOk
        && restCredCleared
        && restHistoryIntact
        && r4.synced
        && r4AuditOk
        && cpRestored.checkpointRevision === 10
        && restoredDbOk,
      `staleProofRejected=${negStalePreMigHostProof.allOk}, resumedAll=${restHostResume.allOk && restAliceResume.allOk && restBobResume.allOk}, credCleared=${restCredCleared}, r4Synced=${r4.synced}, r4AuditOk=${r4AuditOk}, restoredRev=${cpRestored.checkpointRevision}, primaryRev=${primaryPgIsolationCheck.latestRows[0]?.checkpointRevision}`,
    );

    await captureSafeScreenshot(hostPage, path.join(outDir, 'screenshots', 'p6a-02-restored-pg-round4.png'));

    // Final DOM/API privacy audit, public schema untouched check, room closure, zero pageerrors
    stepCtx.step = 'stage4-final-privacy-and-close';
    stepCtx.actor = 'all';
    const allSecretMarkers = [
      SYNTHETIC_FIXTURE_KEY,
      origProofs.host, origProofs.alice, origProofs.bob,
      pgProofs.host, pgProofs.alice, pgProofs.bob,
      restoredProofs.host, restoredProofs.alice, restoredProofs.bob,
    ].filter(Boolean);
    const finalPrivacy = await auditAllThreePlayers({
      hostPage,
      alicePage,
      bobPage,
      roomId: room.roomId,
      invState,
      bgHost,
      bgAlice,
      bgBob,
      runtimeSecretMarkers: allSecretMarkers,
    });

    const allGatewayClean =
      auditAfterR4.length >= 4
      && auditAfterR4.every((e) =>
        e.systemAndUserOnly === true
        && e.allActorAliasesOnly === true
        && e.credentialEchoFree === true
        && e.forbiddenPrivateMarkerFree === true);
    evidence.sanitizedAuditEntryCount = auditAfterR4.length;

    const primaryPublicFinal = listSchemaTables(pgTools, primaryTarget, 'public', redactor);
    const restorePublicFinal = listSchemaTables(pgTools, restoreTarget, 'public', redactor);
    const publicFinalUntouched =
      sameOrderedList(primaryPublicFinal, primaryPublicBaseline)
      && sameOrderedList(restorePublicFinal, restorePublicBaseline);

    stepCtx.actor = 'p6a-host';
    await hostPage.getByRole('button', { name: /关闭房间/ }).click();
    for (const p of allPages) {
      await p.locator('#create-nickname').waitFor({ state: 'visible', timeout: 15_000 });
    }

    const allPageErrors = trackers.flatMap((t) => t.pageErrors);
    recorder.assert(
      lane,
      'p6a-14-final-privacy-close-and-no-pageerrors',
      'Final DOM/API privacy clean across all 3 browsers, all gateway audits leak-free, public schemas untouched in both DBs, clean room close, zero uncaught pageerrors',
      finalPrivacy.allOk && allGatewayClean && publicFinalUntouched && allPageErrors.length === 0,
      `privacy=${formatViewerAuditDetails(finalPrivacy.audits)}, gatewayCalls=${auditAfterR4.length}, gatewayClean=${allGatewayClean}, publicUntouched=${publicFinalUntouched}, pageErrors=${allPageErrors.length}`,
    );

    report.status = 'PASS';
  } catch (err) {
    const enriched = await enrichStepError(lane, stepCtx.step, stepCtx.actor, err, namedPages, redactor);
    const safeMsg = redactor.sanitize(enriched.message);
    recorder.record(lane, 'p6a-fatal', 'Phase 6A acceptance aborted with error', false, safeMsg);
    report.error = safeMsg;
    report.status = 'FAIL';
    exitCode = 1;
  } finally {
    await cleanupAll();
  }

  report.finishedAt = new Date().toISOString();
  report.assertions = recorder.records;
  report.summary = recorder.summary();
  if (report.summary.failed > 0 || report.summary.total === 0) {
    report.status = 'FAIL';
    exitCode = 1;
  }

  const serialized = JSON.stringify(report, null, 2);
  redactor.assertTextSecretFree(serialized, 'summary.json');
  const reportPath = path.join(outDir, 'summary.json');
  fs.writeFileSync(reportPath, serialized, 'utf8');

  console.log('\n=== Phase 6A Browser & Backup/Restore Acceptance Summary ===');
  console.log(`Status: ${report.status}`);
  console.log(`Assertions: ${report.summary.passed} PASS / ${report.summary.failed} FAIL (total ${report.summary.total})`);
  console.log(`Report: ${reportPath}`);
  process.exit(exitCode);
}

main().catch((err) => {
  console.error(`Phase 6A runner error: ${err instanceof Error ? err.message : String(err)}`);
  process.exit(1);
});

#!/usr/bin/env node
import fs from 'node:fs';
import path from 'node:path';
import {
  AssertionRecorder,
  DEFAULT_CHROME_PATH,
  DEFAULT_PLAYWRIGHT_PATH,
  ManagedProcessRegistry,
  Redactor,
  captureSafeScreenshot,
  createTempWorkDir,
  getFreePort,
  loadPlaywright,
  makeTimestamp,
  parseCliArgs,
  prepareIsolatedFixtureServer,
  resolveRepoRoot,
  safeRemoveDir,
  sleep,
  startKestrelFromDll,
  startProductionKestrel,
  startVite,
} from './lib/runtime.mjs';

const SCENARIO_ID = 'clocktower-bell-case';
const SCENARIO_VERSION = 1;
// Never-public server-only keeper guide / keeper notes markers (BuiltInExampleScenario.cs).
// Must NEVER appear in any viewer API response, DOM, or AI context (not even for Host or clue owners).
const KEEPER_ONLY_SECRETS = [
  '【仅服务端秘密】',
  '林澄撕去三日前',
  '蓝墨水压痕',
  '私下替走私商',
  '搬运沉重木箱上楼',
  '走私电报线路败露',
];

// Legitimately discoverable per-owner private clues (BuiltInExampleScenario.cs).
// Allowed ONLY inside the owning player's authoritative viewer projection / [data-testid="scenario-private-clues"]
// after that player passes the corresponding investigation check; strictly forbidden for non-owners,
// before discovery, outside the private clue panel, in public narrative, and in AI gateway context.
const DISCOVERABLE_CLUE_CATALOG = {
  'clue-torn-log': {
    clueId: 'clue-torn-log',
    title: '撕裂的值班日志压痕',
    markers: ['clue-torn-log', '撕裂的值班日志压痕', '镇流共振器'],
  },
  'clue-lin-fear': {
    clueId: 'clue-lin-fear',
    title: '林澄隐瞒的夜班目击',
    markers: ['clue-lin-fear', '林澄隐瞒的夜班目击', '两份未登记的加密电报底稿'],
  },
  'clue-cipher-strip': {
    clueId: 'clue-cipher-strip',
    title: '维护册里的检修口令',
    markers: ['clue-cipher-strip', '维护册里的检修口令', '拉杆顺序'],
  },
  'clue-copper-coil': {
    clueId: 'clue-copper-coil',
    title: '异常谐振接线',
    markers: ['clue-copper-coil', '异常谐振接线', '电磁击锤'],
  },
  'clue-hollow-wall': {
    clueId: 'clue-hollow-wall',
    title: '门后的喘息与共振节拍',
    markers: ['clue-hollow-wall', '门后的喘息与共振节拍', '敲击铁管求救'],
  },
  'clue-brass-key': {
    clueId: 'clue-brass-key',
    title: '卡在齿槽内的黄铜扳手',
    markers: ['clue-brass-key', '卡在齿槽内的黄铜扳手', '黄铜扳手'],
  },
  'clue-resonance-core': {
    clueId: 'clue-resonance-core',
    title: '异质陨铁共振芯',
    markers: ['clue-resonance-core', '异质陨铁共振芯', '异质陨铁', '螺旋细纹的冰冷黑石'],
  },
  'clue-zhou-testimony': {
    clueId: 'clue-zhou-testimony',
    title: '周砚的完整证词',
    markers: ['clue-zhou-testimony', '周砚的完整证词', '怪异摆锤'],
  },
};

const ALL_DISCOVERABLE_CLUE_MARKERS = Object.values(DISCOVERABLE_CLUE_CATALOG).flatMap((entry) => entry.markers);
const RECOVERY_PROOF_PATTERN = /^[0-9a-f]{32}\.[0-9a-f]{32}\.[0-9a-f]{64}$/;

const SYNTHETIC_FIXTURE_KEY = 'SYNTHETIC-PHASE5C-LOCAL-FIXTURE-KEY-ONLY';

function printHelp() {
  console.log(`Phase 5C Browser Acceptance Runner (standalone)

Usage:
  node multiplayer/browser-tests/phase5c/run-phase5c-acceptance.mjs [options]

Options:
  --lane <all|production|fixture>   Lane(s) to run (default: all)
  --playwright-path <path>          Explicit Playwright module path (default: ${DEFAULT_PLAYWRIGHT_PATH})
  --chrome-path <path>              Chrome executable path (default: ${DEFAULT_CHROME_PATH})
  --out-dir <path>                  Output directory for summary.json and screenshots
  --fixture-delay-ms <0..10000>     Synthetic completion delay in ms for pending observation (default: 1200)
  --headed                          Run Chrome with visible window
  --keep-temp                       Keep temporary SQLite / isolated server copy for inspection
  -h, --help                        Show this help
`);
}

function attachPageTrackers(page, label, redactor) {
  const pageErrors = [];
  const consoleErrors = [];
  page.on('pageerror', (err) => {
    pageErrors.push(`[${label}] ${redactor.sanitize(err?.stack || err?.message || String(err))}`);
  });
  page.on('console', (msg) => {
    if (msg.type() === 'error') {
      consoleErrors.push(`[${label}] ${redactor.sanitize(msg.text())}`);
    }
  });
  return { pageErrors, consoleErrors };
}

async function clearRecoveryProofIfPresent(page) {
  const card = page.locator('[data-testid="recovery-proof-card"]');
  if (await card.isVisible().catch(() => false)) {
    const clearBtn = page.locator('[data-testid="recovery-proof-clear"]');
    await clearBtn.click();
    await card.waitFor({ state: 'detached', timeout: 5000 });
  }
}

async function createRoomViaUi(page, baseUrl, nickname, maxPlayers, redactor, actorLabel = 'host') {
  await page.goto(baseUrl, { waitUntil: 'domcontentloaded' });
  await page.locator('#create-nickname').fill(nickname);
  await page.locator('#max-players').fill(String(maxPlayers));

  const [response] = await Promise.all([
    page.waitForResponse((res) => res.url().endsWith('/api/rooms') && res.request().method() === 'POST', {
      timeout: 15_000,
    }),
    page.getByRole('button', { name: /创建房间/ }).click(),
  ]);

  if (!response.ok()) {
    throw new Error(`[${actorLabel}] POST /api/rooms failed with HTTP ${response.status()}`);
  }
  const payload = await response.json();
  if (payload?.playerSessionToken) redactor.register(payload.playerSessionToken);
  if (payload?.recoveryProof) redactor.register(payload.recoveryProof);

  await page.locator('header.lobby-header h1').waitFor({ state: 'visible', timeout: 15_000 });
  await waitForText(page.locator('header.lobby-header .status-pill'), '已连接', 15_000);
  // Wait for SignalR AttachSession + RoomSnapshot round-trip so MemberConnectionChanged does not race later setup.
  await waitForText(page.locator('.player-list li.current .player-state'), '在线', 15_000);
  await clearRecoveryProofIfPresent(page);

  const inviteCode = (await page.locator('header.lobby-header h1').innerText()).trim();
  const roomId = (await page.locator('header.lobby-header .room-id').innerText()).trim();
  return {
    inviteCode,
    roomId,
    recoveryProof: payload?.recoveryProof || '',
  };
}

async function joinRoomViaUi(page, baseUrl, inviteCode, nickname, redactor, actorLabel = 'member') {
  await page.goto(baseUrl, { waitUntil: 'domcontentloaded' });
  await page.locator('#invite-code').fill(inviteCode);
  await page.locator('#join-nickname').fill(nickname);

  const [response] = await Promise.all([
    page.waitForResponse((res) => res.url().endsWith('/api/rooms/join') && res.request().method() === 'POST', {
      timeout: 15_000,
    }),
    page.getByRole('button', { name: /加入房间/ }).click(),
  ]);

  if (!response.ok()) {
    throw new Error(`[${actorLabel}] POST /api/rooms/join failed with HTTP ${response.status()}`);
  }
  const payload = await response.json();
  if (payload?.playerSessionToken) redactor.register(payload.playerSessionToken);
  if (payload?.recoveryProof) redactor.register(payload.recoveryProof);

  await page.locator('header.lobby-header h1').waitFor({ state: 'visible', timeout: 15_000 });
  await waitForText(page.locator('header.lobby-header .status-pill'), '已连接', 15_000);
  // Wait for SignalR AttachSession + RoomSnapshot round-trip so MemberConnectionChanged does not race later setup.
  await waitForText(page.locator('.player-list li.current .player-state'), '在线', 15_000);
  await clearRecoveryProofIfPresent(page);

  return {
    recoveryProof: payload?.recoveryProof || '',
  };
}

async function waitForText(locator, expectedSubstring, timeout = 15_000) {
  const deadline = Date.now() + timeout;
  let last = '';
  while (Date.now() < deadline) {
    try {
      if (await locator.isVisible()) {
        last = (await locator.innerText()).trim();
        if (last.includes(expectedSubstring)) return last;
      }
    } catch {
      // Retry while DOM updates.
    }
    await sleep(120);
  }
  throw new Error(`Timed out waiting for text "${expectedSubstring}". Last seen: "${last}"`);
}

async function waitForCondition(fn, description, timeout = 15_000) {
  const deadline = Date.now() + timeout;
  let lastError = null;
  while (Date.now() < deadline) {
    try {
      const value = await fn();
      if (value) return value;
    } catch (err) {
      lastError = err;
    }
    await sleep(120);
  }
  throw new Error(`Timed out waiting for condition (${description})${lastError ? `: ${lastError.message}` : ''}`);
}

async function readSafePageState(page) {
  if (!page || page.isClosed()) {
    return { closed: true };
  }
  return page.evaluate(() => {
    const isVisible = (el) => {
      if (!el) return false;
      const rect = el.getBoundingClientRect();
      const style = window.getComputedStyle(el);
      return rect.width > 0 && rect.height > 0 && style.display !== 'none' && style.visibility !== 'hidden';
    };
    const textOf = (sel) => document.querySelector(sel)?.textContent?.trim() || '';
    const parseRev = (raw, label) => {
      const m = new RegExp(`${label}\\s*(\\d+)`).exec(raw || '');
      return m ? Number.parseInt(m[1], 10) : null;
    };

    const view = document.querySelector('#create-nickname')
      ? 'home'
      : document.querySelector('header.lobby-header')
        ? 'lobby'
        : 'unknown';

    const playerStates = Array.from(document.querySelectorAll('.player-list .player-state'));
    const readyCount = document.querySelectorAll('.player-list .player-state.ready').length;
    const onlineCount = playerStates.filter((el) => (el.textContent || '').includes('在线')).length;
    const readyBtn = Array.from(document.querySelectorAll('.control-card button'))
      .find((btn) => (btn.textContent || '').includes('切换准备状态'));

    const openEditorBtn = document.querySelector('[data-testid="open-character-editor"]');
    const refreshSheetsBtn = document.querySelector('[data-testid="refresh-character-sheets"]');
    const initFromSheetsBtn = document.querySelector('[data-testid="initialize-from-sheets"]');
    const generateBtn = document.querySelector('[data-testid="narrative-generate-button"]');
    const narrativePanel = document.querySelector('[data-testid="narrative-batch-panel"]');

    // Collect only safe structural status/error banners (never inputs, textareas, proofs, or private clues).
    const safeAlertSelectors = [
      '[data-testid="home-error-banner"]',
      '.control-card .error-banner',
      '.character-room-setup .error-banner',
      '.game-card > .error-banner',
      '[data-testid="server-errors"]',
      '[data-testid="ai-narrative-status"]',
      '[data-testid="narrative-error"]',
      '[data-testid="scenario-error"]',
    ];
    const safeAlerts = [];
    for (const sel of safeAlertSelectors) {
      const el = document.querySelector(sel);
      if (isVisible(el)) {
        const txt = (el.textContent || '').replace(/\s+/g, ' ').trim();
        if (txt) safeAlerts.push(`${sel}:${txt.slice(0, 120)}`);
      }
    }

    return {
      closed: false,
      view,
      conn: textOf('header.lobby-header .status-pill'),
      roomRev: parseRev(textOf('header.lobby-header .header-meta'), '房间版本'),
      roster: textOf('.roster-card h2'),
      readyCount,
      onlineCount,
      readyBtnDisabled: readyBtn ? Boolean(readyBtn.disabled) : null,
      charSetup: document.querySelector('[data-testid="character-room-setup"]')
        ? {
          prepared: textOf('[data-testid="character-prepared-count"]'),
          openBtnText: openEditorBtn ? (openEditorBtn.textContent || '').trim() : '',
          openBtnDisabled: openEditorBtn ? Boolean(openEditorBtn.disabled) : null,
          refreshDisabled: refreshSheetsBtn ? Boolean(refreshSheetsBtn.disabled) : null,
          inputNameVisible: isVisible(document.querySelector('[data-testid="input-name"]')),
          ownSummaryVisible: isVisible(document.querySelector('[data-testid="own-sheet-summary"]')),
          initDisabled: initFromSheetsBtn ? Boolean(initFromSheetsBtn.disabled) : null,
        }
        : null,
      game: document.querySelector('.game-card > .section-heading .revision-stamp')
        ? {
          gameRev: parseRev(textOf('.game-card > .section-heading .revision-stamp'), '游戏版本'),
          sceneTitle: textOf('[data-testid="scenario-current-title"]'),
          narrativeRev: parseRev(textOf('[data-testid="narrative-context-revision"]'), '游戏版本'),
          narrativeScene: textOf('[data-testid="narrative-context-scene"]'),
          batchState: textOf('[data-testid="narrative-batch-state"]'),
          batchCount: textOf('[data-testid="narrative-batch-count"]'),
          panelBusy: narrativePanel ? narrativePanel.getAttribute('aria-busy') : null,
          seq: textOf('[data-testid="ai-narrative-sequence"]'),
          genDisabled: generateBtn ? Boolean(generateBtn.disabled) : null,
          aiCred: textOf('.ai-card .credential-state strong'),
        }
        : null,
      ...(safeAlerts.length > 0 ? { safeAlerts } : {}),
    };
  });
}

async function collectSafeUiDiagnostics(namedPages, redactor) {
  const entries = [];
  for (const { label, page } of namedPages) {
    try {
      const state = await Promise.race([
        readSafePageState(page),
        sleep(2500).then(() => ({ timeout: true })),
      ]);
      entries.push(`${label}=${JSON.stringify(state)}`);
    } catch (err) {
      entries.push(`${label}={diagError:${JSON.stringify(err instanceof Error ? err.message : String(err))}}`);
    }
  }
  return redactor.sanitize(entries.join('; '));
}

async function enrichStepError(lane, step, actor, err, namedPages, redactor) {
  if (err && typeof err === 'object' && err.phase5cDiagnosticAttached) {
    return err;
  }
  const baseMsg = redactor.sanitize(err instanceof Error ? err.message : String(err));
  const diag = namedPages && namedPages.length > 0
    ? await collectSafeUiDiagnostics(namedPages, redactor)
    : 'none';
  const wrapped = new Error(`[${lane}][step=${step}][actor=${actor}] ${baseMsg} | uiState: ${diag}`);
  wrapped.phase5cDiagnosticAttached = true;
  return wrapped;
}

async function waitForRoomRosterSynced(
  namedPages,
  expectedCount,
  { requireAllReady = false, minRoomRevision = 0, timeout = 15_000 } = {},
) {
  const expectedRoster = `${expectedCount} / ${expectedCount} 人`;
  let lastSummary = '';
  await waitForCondition(async () => {
    const states = await Promise.all(namedPages.map(async ({ label, page }) => ({
      label,
      state: await readSafePageState(page),
    })));
    lastSummary = states
      .map(({ label, state }) => `${label}(roster="${state.roster}",online=${state.onlineCount},ready=${state.readyCount},roomRev=${state.roomRev},readyBtnDisabled=${state.readyBtnDisabled})`)
      .join(', ');

    const revisions = states.map(({ state }) => state.roomRev);
    const allSameRev = revisions.every((rev) => typeof rev === 'number' && rev >= minRoomRevision && rev === revisions[0]);
    if (!allSameRev) return false;

    return states.every(({ state }) =>
      state.view === 'lobby'
      && state.conn.includes('已连接')
      && state.roster.includes(expectedRoster)
      && state.onlineCount === expectedCount
      && (!requireAllReady || (state.readyCount === expectedCount && state.readyBtnDisabled === false)));
  }, `room roster synced (${expectedRoster}, requireAllReady=${requireAllReady}, minRev=${minRoomRevision})`, timeout).catch((err) => {
    throw new Error(`${err.message} | lastRoster=${lastSummary}`);
  });
}

async function toggleReadyAndSyncAll(lane, step, namedPages, redactor) {
  let maxRevision = 0;
  for (const { label, page } of namedPages) {
    try {
      const readyBtn = page.getByRole('button', { name: /切换准备状态/ });
      await readyBtn.waitFor({ state: 'visible', timeout: 15_000 });
      await waitForCondition(async () => await readyBtn.isEnabled(), `[${label}] ready button enabled`, 10_000);
      const [response] = await Promise.all([
        page.waitForResponse(
          (res) => res.url().endsWith('/ready') && res.request().method() === 'POST',
          { timeout: 15_000 },
        ),
        readyBtn.click(),
      ]);
      if (!response.ok()) {
        throw new Error(`POST /ready failed with HTTP ${response.status()}`);
      }
      const snapshot = await response.json().catch(() => null);
      if (typeof snapshot?.revision === 'number' && snapshot.revision > maxRevision) {
        maxRevision = snapshot.revision;
      }
      await waitForCondition(async () => await readyBtn.isEnabled(), `[${label}] ready button settled after POST /ready`, 10_000);
    } catch (err) {
      throw await enrichStepError(lane, step, label, err, namedPages, redactor);
    }
  }

  try {
    // Wait until EVERY browser receives all ReadyChanged/RoomSnapshot broadcasts at the converged room revision,
    // avoiding mid-edit RoomSnapshot resets in RoomCharacterSetup.
    await waitForRoomRosterSynced(namedPages, namedPages.length, {
      requireAllReady: true,
      minRoomRevision: maxRevision,
      timeout: 15_000,
    });
  } catch (err) {
    throw await enrichStepError(lane, `${step}:sync`, 'all', err, namedPages, redactor);
  }
}

async function waitForNarrativeSynced(
  namedPages,
  { expectedGameRevision = null, expectedBatchState = '空闲', expectedSceneTitle = null, timeout = 15_000 } = {},
) {
  let lastSummary = '';
  await waitForCondition(async () => {
    const states = await Promise.all(namedPages.map(async ({ label, page }) => ({
      label,
      state: await readSafePageState(page),
    })));
    lastSummary = states
      .map(({ label, state }) => `${label}(gameRev=${state.game?.gameRev},narrRev=${state.game?.narrativeRev},scene="${state.game?.sceneTitle}",narrScene="${state.game?.narrativeScene}",batch="${state.game?.batchState}",busy=${state.game?.panelBusy})`)
      .join(', ');

    return states.every(({ state }) => {
      const g = state.game;
      if (!g) return false;
      if (g.panelBusy !== 'false') return false;
      if (expectedBatchState && !g.batchState.includes(expectedBatchState)) return false;
      if (expectedSceneTitle && (!g.sceneTitle.includes(expectedSceneTitle) || !g.narrativeScene.includes(expectedSceneTitle))) {
        return false;
      }
      if (expectedGameRevision !== null) {
        return g.gameRev === expectedGameRevision && g.narrativeRev === expectedGameRevision;
      }
      return typeof g.gameRev === 'number' && g.narrativeRev === g.gameRev;
    });
  }, `narrative synced (expectedRev=${expectedGameRevision}, state=${expectedBatchState}, scene=${expectedSceneTitle})`, timeout).catch((err) => {
    throw new Error(`${err.message} | lastNarrative=${lastSummary}`);
  });
}

async function submitValidCharacterSheet(
  page,
  characterName,
  privateBackground,
  { lane = 'unknown', step = 'submit-character-sheet', actorLabel = 'unknown', redactor = new Redactor() } = {},
) {
  try {
    await page.locator('[data-testid="character-room-setup"]').waitFor({ state: 'visible', timeout: 15_000 });
    await waitForCondition(
      async () => await page.locator('[data-testid="refresh-character-sheets"]').isEnabled(),
      `[${actorLabel}] character setup initial refresh finished`,
      10_000,
    );

    const openBtn = page.locator('[data-testid="open-character-editor"]');
    await openBtn.waitFor({ state: 'visible', timeout: 10_000 });
    await waitForCondition(async () => await openBtn.isEnabled(), `[${actorLabel}] open-character-editor enabled`, 10_000);

    const inputName = page.locator('[data-testid="input-name"]');
    if (!(await inputName.isVisible().catch(() => false))) {
      const btnText = (await openBtn.innerText()).trim();
      if (btnText.includes('收起编辑器')) {
        throw new Error(`open-character-editor already shows "${btnText}" while [data-testid="input-name"] is not visible`);
      }
      await openBtn.click();
    }

    await inputName.waitFor({ state: 'visible', timeout: 10_000 });
    await inputName.fill(characterName);
    await page.locator('[data-testid="input-background"]').fill(privateBackground);
    await page.locator('[data-testid="btn-fill-480"]').click();
    await page.locator('[data-testid="btn-auto-allocate"]').click();

    const [submitRes] = await Promise.all([
      page.waitForResponse(
        (res) => res.url().endsWith('/game/characters/submit') && res.request().method() === 'POST',
        { timeout: 15_000 },
      ),
      page.locator('[data-testid="btn-submit-character"]').click(),
    ]);
    if (!submitRes.ok() && submitRes.status() !== 400) {
      throw new Error(`POST /game/characters/submit failed with HTTP ${submitRes.status()}`);
    }

    await waitForCondition(async () => {
      if (await page.locator('[data-testid="server-errors"]').isVisible().catch(() => false)) {
        const errText = await page.locator('[data-testid="server-errors"]').innerText();
        throw new Error(`Character validation rejected by server: ${errText}`);
      }
      return page.locator('[data-testid="own-sheet-summary"]').isVisible().catch(() => false);
    }, `own-sheet-summary for ${characterName}`, 15_000);
  } catch (err) {
    throw await enrichStepError(lane, step, actorLabel, err, [{ label: actorLabel, page }], redactor);
  }
}

async function pinBuiltInScenario(hostPage, memberPages) {
  const itemSelector = `[data-testid="scenario-item-${SCENARIO_ID}-v${SCENARIO_VERSION}"]`;
  const selectBtn = hostPage.locator(`[data-testid="scenario-select-btn-${SCENARIO_ID}-v${SCENARIO_VERSION}"]`);

  await hostPage.locator(itemSelector).waitFor({ state: 'visible', timeout: 15_000 });
  const [pinRes] = await Promise.all([
    hostPage.waitForResponse(
      (res) => res.url().endsWith('/scenarios/pin') && res.request().method() === 'POST',
      { timeout: 15_000 },
    ),
    selectBtn.click(),
  ]);
  if (!pinRes.ok()) {
    throw new Error(`POST /scenarios/pin failed with HTTP ${pinRes.status()}`);
  }
  await waitForText(hostPage.locator('[data-testid="scenario-status"]'), '已锁定剧本', 15_000);
  await waitForText(selectBtn, '当前已选定', 10_000);

  for (const memberPage of memberPages) {
    await memberPage.locator('[data-testid="scenario-refresh"]').click();
    await memberPage.locator(`${itemSelector} .scenario-badge.pinned`).waitFor({ state: 'visible', timeout: 10_000 });
  }
}

async function saveSyntheticAiConfig(hostPage, syntheticKey, actorLabel = 'host') {
  const card = hostPage.locator('.ai-card');
  await card.waitFor({ state: 'visible', timeout: 10_000 });
  await card.locator('#ai-key').fill(syntheticKey);
  const [putRes] = await Promise.all([
    hostPage.waitForResponse(
      (res) => res.url().endsWith('/ai-config') && res.request().method() === 'PUT',
      { timeout: 15_000 },
    ),
    card.getByRole('button', { name: /保存配置/ }).click(),
  ]);
  if (!putRes.ok()) {
    throw new Error(`[${actorLabel}] PUT /ai-config failed with HTTP ${putRes.status()}`);
  }
  await waitForText(card.locator('.credential-state strong'), '已配置', 15_000);
  await waitForCondition(
    async () => (await card.locator('#ai-key').inputValue()) === '',
    `[${actorLabel}] ai-key input cleared after save`,
    5000,
  );
  // If narrative workspace is mounted, wait for the room.revision-triggered narrative refresh to finish.
  const narrativePanel = hostPage.locator('[data-testid="narrative-batch-panel"]');
  if (await narrativePanel.isVisible().catch(() => false)) {
    await waitForCondition(
      async () => (await narrativePanel.getAttribute('aria-busy')) === 'false',
      `[${actorLabel}] narrative panel settled after saving AI config`,
      10_000,
    );
  }
}

async function declarePublicAction(page, text, { useCtrlEnter = false, actorLabel = 'unknown' } = {}) {
  const panel = page.locator('[data-testid="narrative-batch-panel"]');
  await panel.waitFor({ state: 'visible', timeout: 15_000 });
  await waitForCondition(
    async () => (await panel.getAttribute('aria-busy')) === 'false',
    `[${actorLabel}] narrative panel idle before declare`,
    15_000,
  );
  const textarea = page.locator('[data-testid="narrative-action-input"]');
  await textarea.waitFor({ state: 'visible', timeout: 15_000 });
  await waitForCondition(async () => await textarea.isEnabled(), `[${actorLabel}] narrative textarea enabled`, 15_000);
  await textarea.fill(text);

  const declareResponsePromise = page.waitForResponse(
    (res) => res.url().endsWith('/game/narrative/declare') && res.request().method() === 'POST',
    { timeout: 15_000 },
  );
  if (useCtrlEnter) {
    await textarea.focus();
    await textarea.press('Control+Enter');
  } else {
    await page.locator('[data-testid="narrative-declare-submit"]').click();
  }

  const declareRes = await declareResponsePromise;
  if (!declareRes.ok()) {
    let serverCode = '';
    try {
      const body = await declareRes.json();
      serverCode = typeof body?.code === 'string' ? body.code : '';
    } catch {
      // Ignore non-JSON body.
    }
    throw new Error(`[${actorLabel}] POST /game/narrative/declare failed with HTTP ${declareRes.status()} (code=${serverCode || 'none'})`);
  }

  await page.locator('[data-testid="narrative-batch-submitted"]').waitFor({ state: 'visible', timeout: 15_000 });
}

async function checkDomFreeOfMarkers(page, markers) {
  return page.evaluate((list) => {
    const bodyText = document.body?.innerText || '';
    const html = document.documentElement?.outerHTML || '';
    const hits = [];
    for (const marker of list) {
      if (bodyText.includes(marker) || html.includes(marker)) {
        hits.push(true);
      }
    }
    return hits.length === 0;
  }, markers);
}

function sameStringSet(actual, expected) {
  if (!Array.isArray(actual) || !Array.isArray(expected) || actual.length !== expected.length) {
    return false;
  }
  const actualSet = new Set(actual);
  if (actualSet.size !== expected.length) return false;
  return expected.every((item) => actualSet.has(item));
}

function getForbiddenClueMarkers(authorizedClueIds) {
  const allowed = new Set(authorizedClueIds || []);
  const markers = [];
  for (const [clueId, entry] of Object.entries(DISCOVERABLE_CLUE_CATALOG)) {
    if (!allowed.has(clueId)) {
      markers.push(...entry.markers);
    }
  }
  return markers;
}

async function checkDomFreeOfMarkersExcludingSelector(page, markers, excludeSelector) {
  return page.evaluate(
    ({ list, selector }) => {
      const clone = document.documentElement ? document.documentElement.cloneNode(true) : null;
      if (!clone) return true;
      if (selector) {
        for (const el of clone.querySelectorAll(selector)) {
          el.remove();
        }
      }
      const text = clone.textContent || '';
      const html = clone.outerHTML || '';
      for (const marker of list) {
        if (text.includes(marker) || html.includes(marker)) {
          return false;
        }
      }
      return true;
    },
    { list: markers, selector: excludeSelector },
  );
}

async function checkSelectorFreeOfMarkers(page, selector, markers) {
  return page.evaluate(
    ({ sel, list }) => {
      const el = document.querySelector(sel);
      if (!el) return true;
      const text = el.textContent || '';
      const html = el.outerHTML || '';
      for (const marker of list) {
        if (text.includes(marker) || html.includes(marker)) {
          return false;
        }
      }
      return true;
    },
    { sel: selector, list: markers },
  );
}

async function fetchViewerGameSnapshotFromPage(page, roomId) {
  return page.evaluate(async (targetRoomId) => {
    const raw = sessionStorage.getItem('trpg-multiplayer:player-session');
    if (!raw) return { ok: false, status: -1, viewerPlayerId: '', snapshot: null };
    const parsed = JSON.parse(raw);
    const token = parsed?.playerSessionToken;
    const viewerPlayerId = typeof parsed?.playerId === 'string' ? parsed.playerId : '';
    if (!token) return { ok: false, status: -1, viewerPlayerId, snapshot: null };
    const res = await fetch(`/api/rooms/${targetRoomId}/game`, {
      method: 'GET',
      headers: { Authorization: `Bearer ${token}`, Accept: 'application/json' },
    });
    if (!res.ok) return { ok: false, status: res.status, viewerPlayerId, snapshot: null };
    const snapshot = await res.json();
    return { ok: true, status: res.status, viewerPlayerId, snapshot };
  }, roomId);
}

async function auditViewerProjectionAndPrivacy({
  page,
  roomId,
  expectLastAttempt,
  expectedActionId = null,
  expectedPassed = null,
  expectedAuthorizedClueIds = null,
  otherPrivateBackgrounds = [],
  extraForbiddenDomMarkers = [],
  checkNarrativeClean = false,
  allPrivateBackgrounds = [],
}) {
  const apiRes = await fetchViewerGameSnapshotFromPage(page, roomId);
  const apiOk = Boolean(apiRes.ok && apiRes.snapshot?.scenario);
  if (!apiOk) {
    const checks = {
      apiOk: false,
      ownHpOnly: false,
      apiAttemptOk: false,
      apiCluesOk: false,
      domAttemptOk: false,
      domCluesOk: false,
      apiKeeperSecretFree: false,
      apiUnauthorizedClueFree: false,
      apiOtherBgFree: false,
      domKeeperSecretFree: false,
      domUnauthorizedClueFree: false,
      domOtherBgFree: false,
      domExtraSecretFree: false,
      domOutsideClueBoxFree: false,
      publicNarrativeClean: false,
    };
    return { allOk: false, attemptPassed: null, authorizedClueCount: 0, checks };
  }

  const snapshot = apiRes.snapshot;
  const scenario = snapshot.scenario;
  const apiAttempt = scenario.viewerLastAttempt ?? null;
  const apiClues = Array.isArray(scenario.viewerDiscoveredClues) ? scenario.viewerDiscoveredClues : [];
  const apiClueIds = apiClues.map((c) => c.clueId);

  const hpChars = (snapshot.characters || []).filter((c) => c.health !== null && c.health !== undefined);
  const ownHpApiOnly = hpChars.length === 1 && (!apiRes.viewerPlayerId || hpChars[0].ownerPlayerId === apiRes.viewerPlayerId);
  const ownHpDomCount = await page.locator('[data-testid="character-health"]').count();
  const ownHpOnly = ownHpApiOnly && ownHpDomCount === 1;

  let apiAttemptOk = false;
  let authorizedClueIds = [];
  if (!expectLastAttempt) {
    apiAttemptOk = apiAttempt === null;
    authorizedClueIds = [];
  } else {
    apiAttemptOk =
      Boolean(apiAttempt)
      && (!expectedActionId || apiAttempt.actionId === expectedActionId)
      && typeof apiAttempt.passed === 'boolean'
      && (expectedPassed === null || apiAttempt.passed === expectedPassed);
    if (Array.isArray(expectedAuthorizedClueIds)) {
      authorizedClueIds = expectedAuthorizedClueIds;
    } else {
      authorizedClueIds = apiAttempt?.passed === true ? ['clue-torn-log'] : [];
    }
  }

  const apiCluesOk =
    sameStringSet(apiClueIds, authorizedClueIds)
    && apiClues.every((clue) => {
      const def = DISCOVERABLE_CLUE_CATALOG[clue.clueId];
      return Boolean(def) && clue.title === def.title;
    });

  const domScenario = await page.evaluate(() => {
    const attemptEl = document.querySelector('[data-testid="scenario-last-attempt"]');
    const attemptVisible = Boolean(attemptEl);
    const attemptText = attemptEl?.textContent?.trim() || '';
    const cluesBox = document.querySelector('[data-testid="scenario-private-clues"]');
    const cluesBoxText = cluesBox?.textContent?.trim() || '';
    const clueItems = Array.from(
      document.querySelectorAll('[data-testid="scenario-private-clues"] [data-testid^="scenario-clue-"]'),
    ).map((el) => ({
      clueId: (el.getAttribute('data-testid') || '').replace(/^scenario-clue-/, ''),
      title: el.querySelector('strong')?.textContent?.trim() || '',
    }));
    return { attemptVisible, attemptText, cluesBoxText, clueItems };
  });

  const domAttemptOk = !expectLastAttempt
    ? !domScenario.attemptVisible
    : domScenario.attemptVisible && domScenario.attemptText.includes(apiAttempt?.passed ? '通过' : '未通过');

  const domClueIds = domScenario.clueItems.map((item) => item.clueId);
  const domCluesOk = authorizedClueIds.length === 0
    ? domClueIds.length === 0 && domScenario.cluesBoxText.includes('尚未发现任何私密线索')
    : sameStringSet(domClueIds, authorizedClueIds)
      && domScenario.clueItems.every((item) => {
        const def = DISCOVERABLE_CLUE_CATALOG[item.clueId];
        return Boolean(def) && item.title === def.title;
      });

  const apiJson = JSON.stringify(snapshot);
  const forbiddenClueMarkers = getForbiddenClueMarkers(authorizedClueIds);
  const apiKeeperSecretFree = KEEPER_ONLY_SECRETS.every((m) => !apiJson.includes(m));
  const apiUnauthorizedClueFree = forbiddenClueMarkers.every((m) => !apiJson.includes(m));
  const apiOtherBgFree = otherPrivateBackgrounds.every((m) => !apiJson.includes(m));

  const domKeeperSecretFree = await checkDomFreeOfMarkers(page, KEEPER_ONLY_SECRETS);
  const domUnauthorizedClueFree = forbiddenClueMarkers.length === 0 || await checkDomFreeOfMarkers(page, forbiddenClueMarkers);
  const domOtherBgFree = otherPrivateBackgrounds.length === 0 || await checkDomFreeOfMarkers(page, otherPrivateBackgrounds);
  const domExtraSecretFree = extraForbiddenDomMarkers.length === 0 || await checkDomFreeOfMarkers(page, extraForbiddenDomMarkers);
  const domOutsideClueBoxFree = await checkDomFreeOfMarkersExcludingSelector(
    page,
    ALL_DISCOVERABLE_CLUE_MARKERS,
    '[data-testid="scenario-private-clues"]',
  );

  const publicNarrativeClean = !checkNarrativeClean
    || await checkSelectorFreeOfMarkers(page, '[data-testid="narrative-workspace"]', [
      ...KEEPER_ONLY_SECRETS,
      ...ALL_DISCOVERABLE_CLUE_MARKERS,
      ...allPrivateBackgrounds,
      ...extraForbiddenDomMarkers,
    ]);

  const checks = {
    apiOk,
    ownHpOnly,
    apiAttemptOk,
    apiCluesOk,
    domAttemptOk,
    domCluesOk,
    apiKeeperSecretFree,
    apiUnauthorizedClueFree,
    apiOtherBgFree,
    domKeeperSecretFree,
    domUnauthorizedClueFree,
    domOtherBgFree,
    domExtraSecretFree,
    domOutsideClueBoxFree,
    publicNarrativeClean,
  };
  const allOk = Object.values(checks).every(Boolean);
  return {
    allOk,
    attemptPassed: apiAttempt ? Boolean(apiAttempt.passed) : null,
    authorizedClueCount: authorizedClueIds.length,
    checks,
  };
}

function formatViewerAuditDetails(audits) {
  return Object.entries(audits)
    .map(([label, audit]) => {
      const failedKeys = Object.entries(audit.checks)
        .filter(([, ok]) => !ok)
        .map(([k]) => k);
      const flags = Object.entries(audit.checks)
        .map(([k, ok]) => `${k}=${ok}`)
        .join(',');
      return `${label}(allOk=${audit.allOk},passed=${audit.attemptPassed},clues=${audit.authorizedClueCount},failed=[${failedKeys.join('|')}],${flags})`;
    })
    .join('; ');
}

async function readTimelineSnapshot(page) {
  return page.evaluate(() => {
    const seqBadge = document.querySelector('[data-testid="ai-narrative-sequence"]')?.textContent?.trim() || '';
    const summary = document.querySelector('[data-testid="ai-narrative-timeline-summary"]')?.textContent?.trim() || '';
    const items = Array.from(document.querySelectorAll('[data-testid="ai-narrative-list"] > li')).map((li) => ({
      testId: li.getAttribute('data-testid') || '',
      hasLatestBadge: Boolean(li.querySelector('[data-testid="ai-narrative-entry-latest"]')),
      latestText: li.querySelector('[data-testid="ai-narrative-entry-latest"]')?.textContent?.trim() || '',
      text: li.querySelector('[data-testid="ai-narrative-entry-text"]')?.textContent?.trim() || '',
    }));
    return { seqBadge, summary, items };
  });
}

async function probeNarrativeApiFromPage(page, method, pathUrl, bodyObj = null) {
  return page.evaluate(
    async ({ methodArg, urlArg, bodyArg }) => {
      const raw = sessionStorage.getItem('trpg-multiplayer:player-session');
      if (!raw) return { status: -1, code: 'no_session' };
      const parsed = JSON.parse(raw);
      const token = parsed?.playerSessionToken;
      if (!token) return { status: -1, code: 'no_token' };
      const headers = { Authorization: `Bearer ${token}`, Accept: 'application/json' };
      const init = { method: methodArg, headers };
      if (bodyArg !== null) {
        headers['Content-Type'] = 'application/json';
        init.body = JSON.stringify(bodyArg);
      }
      const res = await fetch(urlArg, init);
      let code = '';
      try {
        const json = await res.json();
        code = typeof json?.code === 'string' ? json.code : '';
      } catch {
        // Ignore non-JSON error body.
      }
      return { status: res.status, code };
    },
    { methodArg: method, urlArg: pathUrl, bodyArg: bodyObj },
  );
}

async function runProductionLane({ browser, repoRoot, outDir, tempRoot, registry, recorder, redactor }) {
  const lane = 'production';
  console.log(`\n=== Running Lane: ${lane} (no AI credentials) ===`);
  fs.mkdirSync(tempRoot, { recursive: true });

  const apiPort = await getFreePort('127.0.0.1');
  const vitePort = await getFreePort('127.0.0.1');
  const sqlitePath = path.join(tempRoot, 'production-campaign.sqlite');
  const baseUrl = `http://127.0.0.1:${vitePort}`;

  let kestrelProc = null;
  let viteProc = null;
  const contexts = [];
  const trackers = [];
  let namedPages = [];
  const stepCtx = { step: 'bootstrap', actor: 'runner' };

  try {
    kestrelProc = await startProductionKestrel({ repoRoot, apiPort, sqlitePath, registry });
    viteProc = await startVite({ repoRoot, vitePort, apiPort, registry });

    const hostCtx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const aliceCtx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const bobCtx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    contexts.push(hostCtx, aliceCtx, bobCtx);

    const hostPage = await hostCtx.newPage();
    const alicePage = await aliceCtx.newPage();
    const bobPage = await bobCtx.newPage();
    namedPages = [
      { label: 'prod-host', page: hostPage },
      { label: 'prod-alice', page: alicePage },
      { label: 'prod-bob', page: bobPage },
    ];
    trackers.push(
      attachPageTrackers(hostPage, 'prod-host', redactor),
      attachPageTrackers(alicePage, 'prod-alice', redactor),
      attachPageTrackers(bobPage, 'prod-bob', redactor),
    );

    // 1. Create / Join 3 players
    stepCtx.step = 'prod-create-join';
    stepCtx.actor = 'prod-host';
    const room = await createRoomViaUi(hostPage, baseUrl, '房主顾明', 3, redactor, 'prod-host');
    stepCtx.actor = 'prod-alice';
    await joinRoomViaUi(alicePage, baseUrl, room.inviteCode, '调查员林晚', redactor, 'prod-alice');
    stepCtx.actor = 'prod-bob';
    await joinRoomViaUi(bobPage, baseUrl, room.inviteCode, '调查员周衡', redactor, 'prod-bob');

    stepCtx.actor = 'all';
    await waitForRoomRosterSynced(namedPages, 3);
    recorder.assert(lane, 'prod-01-create-join', '3 isolated contexts create/join and sync live roster', true, '3/3 connected');

    // 2. Choose pinned scenario + non-host readonly + zero keeper secrets
    stepCtx.step = 'prod-pin-scenario';
    stepCtx.actor = 'prod-alice';
    const aliceHasSelectBtn = (await alicePage.locator(`[data-testid="scenario-select-btn-${SCENARIO_ID}-v${SCENARIO_VERSION}"]`).count()) > 0;
    const aliceReadonlyNote = await alicePage.locator('[data-testid="scenario-member-readonly-note"]').isVisible();
    recorder.assert(
      lane,
      'prod-02-scenario-authority',
      'Non-host sees readonly scenario note and no pin button',
      !aliceHasSelectBtn && aliceReadonlyNote,
    );

    stepCtx.actor = 'prod-host';
    await pinBuiltInScenario(hostPage, [alicePage, bobPage]);
    const preGameForbiddenMarkers = [...KEEPER_ONLY_SECRETS, ...ALL_DISCOVERABLE_CLUE_MARKERS];
    const noSecretsAfterPin = (
      await Promise.all([hostPage, alicePage, bobPage].map((p) => checkDomFreeOfMarkers(p, preGameForbiddenMarkers)))
    ).every(Boolean);
    recorder.assert(
      lane,
      'prod-03-scenario-pinned',
      'Host pins clocktower-bell-case v1 with zero server-private secrets in DOM',
      noSecretsAfterPin,
    );

    // 3. Ready + valid character submission + Host start from sheets
    stepCtx.step = 'prod-ready-sync';
    stepCtx.actor = 'all';
    await toggleReadyAndSyncAll(lane, 'prod-ready-sync', namedPages, redactor);

    const bgHost = 'PRIVATE_BG_HOST_901 仅档案员自知';
    const bgAlice = 'PRIVATE_BG_ALICE_902 仅记者自知';
    const bgBob = 'PRIVATE_BG_BOB_903 仅技师自知';
    redactor.register(bgHost);
    redactor.register(bgAlice);
    redactor.register(bgBob);

    stepCtx.step = 'prod-char-setup-host';
    stepCtx.actor = 'prod-host';
    await submitValidCharacterSheet(hostPage, '档案员沈砚', bgHost, { lane, step: stepCtx.step, actorLabel: 'prod-host', redactor });
    stepCtx.step = 'prod-char-setup-alice';
    stepCtx.actor = 'prod-alice';
    await submitValidCharacterSheet(alicePage, '记者苏禾', bgAlice, { lane, step: stepCtx.step, actorLabel: 'prod-alice', redactor });
    stepCtx.step = 'prod-char-setup-bob';
    stepCtx.actor = 'prod-bob';
    await submitValidCharacterSheet(bobPage, '技师陆衡', bgBob, { lane, step: stepCtx.step, actorLabel: 'prod-bob', redactor });

    stepCtx.step = 'prod-initialize-from-sheets';
    stepCtx.actor = 'prod-host';
    const [refreshSheetsRes] = await Promise.all([
      hostPage.waitForResponse(
        (res) => res.url().endsWith('/game/characters') && res.request().method() === 'GET',
        { timeout: 15_000 },
      ),
      hostPage.locator('[data-testid="refresh-character-sheets"]').click(),
    ]);
    if (!refreshSheetsRes.ok()) {
      throw new Error(`[prod-host] GET /game/characters failed with HTTP ${refreshSheetsRes.status()}`);
    }
    await waitForText(hostPage.locator('[data-testid="character-prepared-count"]'), '已提交 3 / 3', 15_000);
    const aliceHasStartBtn = (await alicePage.locator('[data-testid="initialize-from-sheets"]').count()) > 0;
    recorder.assert(lane, 'prod-04-sheets-ready', 'All 3 valid sheets submitted and only Host can initialize game', !aliceHasStartBtn);

    const [initRes] = await Promise.all([
      hostPage.waitForResponse(
        (res) => res.url().endsWith('/game/initialize-from-sheets') && res.request().method() === 'POST',
        { timeout: 15_000 },
      ),
      hostPage.locator('[data-testid="initialize-from-sheets"]').click(),
    ]);
    if (!initRes.ok()) {
      throw new Error(`[prod-host] POST /game/initialize-from-sheets failed with HTTP ${initRes.status()}`);
    }
    const initGame = await initRes.json();
    stepCtx.actor = 'all';
    await waitForNarrativeSynced(namedPages, {
      expectedGameRevision: initGame.revision,
      expectedBatchState: '空闲',
      expectedSceneTitle: '钟楼门厅',
    });
    for (const p of [hostPage, alicePage, bobPage]) {
      await p.locator('[data-testid="ai-narrative-empty"]').waitFor({ state: 'visible', timeout: 10_000 });
    }
    recorder.assert(lane, 'prod-05-game-start', 'Game initializes into pinned scene 钟楼门厅 and narrative workspace loads on all 3 browsers', true);

    // 4. Private data isolation (own HP only + private investigation attempt/clue + zero background/keeper-secret leak)
    stepCtx.step = 'prod-private-investigation';
    stepCtx.actor = 'prod-alice';
    const [searchRes] = await Promise.all([
      alicePage.waitForResponse(
        (res) => res.url().endsWith('/game/investigation/search') && res.request().method() === 'POST',
        { timeout: 15_000 },
      ),
      alicePage.locator('[data-testid="scenario-action-inspect-logbook"]').click(),
    ]);
    if (!searchRes.ok()) {
      throw new Error(`[prod-alice] POST /game/investigation/search failed with HTTP ${searchRes.status()}`);
    }
    const searchGame = await searchRes.json();
    const prodSearchAttempt = searchGame?.scenario?.viewerLastAttempt ?? null;
    const prodSearchAttemptValid =
      Boolean(prodSearchAttempt)
      && prodSearchAttempt.actionId === 'inspect-logbook'
      && typeof prodSearchAttempt.passed === 'boolean';
    const prodExpectedAliceClueIds = prodSearchAttempt?.passed === true ? ['clue-torn-log'] : [];
    const prodSearchClueIds = Array.isArray(searchGame?.scenario?.viewerDiscoveredClues)
      ? searchGame.scenario.viewerDiscoveredClues.map((c) => c.clueId)
      : [];
    const prodSearchCluesMatchPassed = prodSearchAttemptValid && sameStringSet(prodSearchClueIds, prodExpectedAliceClueIds);

    await alicePage.locator('[data-testid="scenario-last-attempt"]').waitFor({ state: 'visible', timeout: 15_000 });
    // Ensure all 3 browsers synced to the new game revision before checking isolation and declaring actions.
    stepCtx.actor = 'all';
    await waitForNarrativeSynced(namedPages, {
      expectedGameRevision: searchGame.revision,
      expectedBatchState: '空闲',
    });

    const allProdPrivateBgs = [bgHost, bgAlice, bgBob];
    const [prodHostAudit, prodAliceAudit, prodBobAudit] = await Promise.all([
      auditViewerProjectionAndPrivacy({
        page: hostPage,
        roomId: room.roomId,
        expectLastAttempt: false,
        otherPrivateBackgrounds: [bgAlice, bgBob],
        checkNarrativeClean: true,
        allPrivateBackgrounds: allProdPrivateBgs,
      }),
      auditViewerProjectionAndPrivacy({
        page: alicePage,
        roomId: room.roomId,
        expectLastAttempt: true,
        expectedActionId: 'inspect-logbook',
        expectedPassed: prodSearchAttempt?.passed ?? null,
        expectedAuthorizedClueIds: prodExpectedAliceClueIds,
        otherPrivateBackgrounds: [bgHost, bgBob],
        checkNarrativeClean: true,
        allPrivateBackgrounds: allProdPrivateBgs,
      }),
      auditViewerProjectionAndPrivacy({
        page: bobPage,
        roomId: room.roomId,
        expectLastAttempt: false,
        otherPrivateBackgrounds: [bgHost, bgAlice],
        checkNarrativeClean: true,
        allPrivateBackgrounds: allProdPrivateBgs,
      }),
    ]);

    const prodIsolationPassed =
      prodSearchAttemptValid
      && prodSearchCluesMatchPassed
      && prodHostAudit.allOk
      && prodAliceAudit.allOk
      && prodBobAudit.allOk;
    const prodIsolationDetails = prodIsolationPassed
      ? `alicePassed=${prodSearchAttempt?.passed}, aliceClueCount=${prodAliceAudit.authorizedClueCount}, allViewerChecksOk=true`
      : `searchAttemptValid=${prodSearchAttemptValid}, searchCluesMatchPassed=${prodSearchCluesMatchPassed}; ${formatViewerAuditDetails({
        host: prodHostAudit,
        alice: prodAliceAudit,
        bob: prodBobAudit,
      })}`;

    recorder.assert(
      lane,
      'prod-06-private-isolation',
      'Private HP, backgrounds, investigation attempt/clues, and keeper secrets remain strictly isolated',
      prodIsolationPassed,
      prodIsolationDetails,
    );

    // 5. Public declarations, Ctrl+Enter, duplicate lock, raw text non-disclosure, host authority, missing-key guidance
    stepCtx.step = 'prod-public-declarations';
    stepCtx.actor = 'prod-host';
    const hostAction = '查看柜台上的值班日志边角并倾听楼上传来的风声。';
    const aliceAction = '向柜台后的话务员点头致意并询问昨夜钟声响起的时间。';

    await declarePublicAction(hostPage, hostAction, { useCtrlEnter: true, actorLabel: 'prod-host' });
    for (const p of [hostPage, alicePage, bobPage]) {
      await waitForText(p.locator('[data-testid="narrative-batch-count"]'), '1 人已提交', 15_000);
    }
    const hostInputDisabled = await hostPage.locator('[data-testid="narrative-action-input"]').isDisabled();
    const hostSubmitDisabled = await hostPage.locator('[data-testid="narrative-declare-submit"]').isDisabled();
    const hostDupHint = await hostPage.locator('[data-testid="narrative-submit-hint"]').innerText();
    const rawHostActionHiddenFromOthers =
      (await checkDomFreeOfMarkers(alicePage, [hostAction]))
      && (await checkDomFreeOfMarkers(bobPage, [hostAction]));

    recorder.assert(
      lane,
      'prod-07-ctrl-enter-and-duplicate',
      'Ctrl+Enter submits declaration, locks duplicate submission, and keeps raw action text hidden from other viewers',
      hostInputDisabled && hostSubmitDisabled && hostDupHint.includes('不可重复提交') && rawHostActionHiddenFromOthers,
    );

    stepCtx.actor = 'prod-alice';
    await declarePublicAction(alicePage, aliceAction, { useCtrlEnter: false, actorLabel: 'prod-alice' });
    for (const p of [hostPage, alicePage, bobPage]) {
      await waitForText(p.locator('[data-testid="narrative-batch-count"]'), '2 人已提交', 15_000);
    }

    const aliceHasGenBtn = (await alicePage.locator('[data-testid="narrative-generate-button"]').count()) > 0;
    const bobHasGenBtn = (await bobPage.locator('[data-testid="narrative-generate-button"]').count()) > 0;
    const aliceAuthorityNote = await alicePage.locator('[data-testid="narrative-host-authority-note"]').innerText();
    const gameRevText = await alicePage.locator('[data-testid="narrative-context-revision"]').innerText();
    const revMatch = /(\d+)/.exec(gameRevText);
    const currentRev = revMatch ? Number.parseInt(revMatch[1], 10) : 1;
    const unauthGen = await probeNarrativeApiFromPage(
      alicePage,
      'POST',
      `/api/rooms/${room.roomId}/game/narrative/generate`,
      { expectedGameRevision: currentRev },
    );

    recorder.assert(
      lane,
      'prod-08-host-authority',
      'Non-host cannot generate in UI and server rejects direct unauthorized POST /generate with 403',
      !aliceHasGenBtn
        && !bobHasGenBtn
        && aliceAuthorityNote.includes('仅房主可发起')
        && unauthGen.status === 403
        && unauthGen.code === 'narrative_not_eligible',
      `status=${unauthGen.status}, code=${unauthGen.code}`,
    );

    const hostGenDisabled = await hostPage.locator('[data-testid="narrative-generate-button"]').isDisabled();
    const missingKeyHint = await hostPage.locator('[data-testid="narrative-generate-hint"]').innerText();
    recorder.assert(
      lane,
      'prod-09-missing-key-guidance',
      'Host without API key sees disabled generate button and explicit missing-key guidance',
      hostGenDisabled && missingKeyHint.includes('请在上方房主 AI 配置中设置 API 密钥，以启用叙事。'),
    );

    // 6. Refresh / reconnect
    stepCtx.step = 'prod-refresh-reconnect';
    stepCtx.actor = 'prod-alice';
    await alicePage.reload({ waitUntil: 'domcontentloaded' });
    await waitForText(alicePage.locator('header.lobby-header h1'), room.inviteCode, 15_000);
    await waitForText(alicePage.locator('header.lobby-header .status-pill'), '已连接', 15_000);
    await waitForText(alicePage.locator('.player-list li.current .player-state'), '在线', 15_000);
    await waitForText(alicePage.locator('[data-testid="scenario-current-title"]'), '钟楼门厅', 15_000);
    await waitForText(alicePage.locator('[data-testid="narrative-batch-count"]'), '2 人已提交', 15_000);
    const aliceStillSubmitted = await alicePage.locator('[data-testid="narrative-batch-submitted"]').isVisible();
    recorder.assert(
      lane,
      'prod-10-refresh-reconnect',
      'Reload restores session, SignalR connection, pinned scene, and narrative batch state',
      aliceStillSubmitted,
    );

    // Safe desktop screenshots before resizing
    await captureSafeScreenshot(hostPage, path.join(outDir, 'screenshots', 'prod-01-host-desktop.png'));
    await captureSafeScreenshot(alicePage, path.join(outDir, 'screenshots', 'prod-02-alice-desktop.png'));

    // 7. Mobile 390px overflow check
    await hostPage.setViewportSize({ width: 390, height: 844 });
    await sleep(300);
    const overflowMetrics = await hostPage.evaluate(() => {
      const docEl = document.documentElement;
      const workspace = document.querySelector('[data-testid="narrative-workspace"]');
      const rect = workspace ? workspace.getBoundingClientRect() : null;
      return {
        innerWidth: window.innerWidth,
        scrollWidth: docEl.scrollWidth,
        workspaceRight: rect ? Math.ceil(rect.right) : 0,
      };
    });
    const noHorizontalOverflow =
      overflowMetrics.scrollWidth <= overflowMetrics.innerWidth + 1
      && overflowMetrics.workspaceRight <= overflowMetrics.innerWidth + 1;
    recorder.assert(
      lane,
      'prod-11-mobile-390-overflow',
      'Mobile 390px viewport has no horizontal overflow',
      noHorizontalOverflow,
      `innerWidth=${overflowMetrics.innerWidth}, scrollWidth=${overflowMetrics.scrollWidth}, workspaceRight=${overflowMetrics.workspaceRight}`,
    );
    await captureSafeScreenshot(hostPage, path.join(outDir, 'screenshots', 'prod-03-host-mobile-390.png'));
    await hostPage.setViewportSize({ width: 1440, height: 900 });

    // 8. Host closes room
    stepCtx.step = 'prod-room-close';
    stepCtx.actor = 'prod-host';
    await hostPage.getByRole('button', { name: /关闭房间/ }).click();
    for (const p of [hostPage, alicePage, bobPage]) {
      await p.locator('#create-nickname').waitFor({ state: 'visible', timeout: 15_000 });
    }
    recorder.assert(lane, 'prod-12-room-close', 'Host room closure returns all 3 browsers to HomeView', true);

    const allPageErrors = trackers.flatMap((t) => t.pageErrors);
    recorder.assert(
      lane,
      'prod-13-no-pageerrors',
      'Zero uncaught browser page errors during production smoke lane',
      allPageErrors.length === 0,
      allPageErrors.length > 0 ? allPageErrors.join(' | ') : '0 pageerrors',
    );

    return { status: 'PASS', pageErrors: allPageErrors };
  } catch (err) {
    throw await enrichStepError(lane, stepCtx.step, stepCtx.actor, err, namedPages, redactor);
  } finally {
    for (const ctx of contexts) {
      await ctx.close().catch(() => {});
    }
    await registry.stopProcess(viteProc);
    await registry.stopProcess(kestrelProc);
  }
}

async function runFixtureLane({ browser, repoRoot, outDir, tempRoot, fixtureDelayMs, registry, recorder, redactor }) {
  const lane = 'fixture';
  console.log(`\n=== Running Lane: ${lane} (isolated synthetic AI completion gateway) ===`);
  fs.mkdirSync(tempRoot, { recursive: true });

  redactor.register(SYNTHETIC_FIXTURE_KEY);

  let isolated;
  try {
    isolated = prepareIsolatedFixtureServer({ repoRoot, tempRoot: path.join(tempRoot, 'isolated-server') });
  } catch (err) {
    const safeMsg = redactor.sanitize(err instanceof Error ? err.message : String(err));
    recorder.record(lane, 'fix-00-isolated-build', 'Build disposable isolated server copy with deterministic fixture gateway', false, safeMsg);
    return { status: 'UNAVAILABLE', reason: safeMsg };
  }
  recorder.assert(lane, 'fix-00-isolated-build', 'Built disposable isolated server copy outside repo overriding only IAiCompletionGateway', true);

  const apiPort = await getFreePort('127.0.0.1');
  const vitePort = await getFreePort('127.0.0.1');
  const sqlitePath = path.join(tempRoot, 'fixture-campaign.sqlite');
  const auditLogPath = path.join(tempRoot, 'fixture-audit.jsonl');
  const baseUrl = `http://127.0.0.1:${vitePort}`;

  const fixtureEnv = {
    PHASE5C_FIXTURE_AUDIT_LOG: auditLogPath,
    PHASE5C_FIXTURE_DELAY_MS: String(fixtureDelayMs),
  };

  let kestrelProc = null;
  let viteProc = null;
  const contexts = [];
  const trackers = [];
  let namedPages = [];
  const stepCtx = { step: 'bootstrap', actor: 'runner' };

  try {
    kestrelProc = await startKestrelFromDll({
      name: 'kestrel-fixture',
      dllPath: isolated.dllPath,
      cwd: isolated.dstApiDir,
      apiPort,
      sqlitePath,
      extraEnv: fixtureEnv,
      registry,
    });
    viteProc = await startVite({ repoRoot, vitePort, apiPort, registry });

    const hostCtx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const aliceCtx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const bobCtx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    contexts.push(hostCtx, aliceCtx, bobCtx);

    const hostPage = await hostCtx.newPage();
    const alicePage = await aliceCtx.newPage();
    const bobPage = await bobCtx.newPage();
    namedPages = [
      { label: 'fix-host', page: hostPage },
      { label: 'fix-alice', page: alicePage },
      { label: 'fix-bob', page: bobPage },
    ];
    trackers.push(
      attachPageTrackers(hostPage, 'fix-host', redactor),
      attachPageTrackers(alicePage, 'fix-alice', redactor),
      attachPageTrackers(bobPage, 'fix-bob', redactor),
    );

    // 1. Setup 3-player room with pinned scenario + valid sheets + private investigation state
    stepCtx.step = 'fix-create-join';
    stepCtx.actor = 'fix-host';
    const roomA = await createRoomViaUi(hostPage, baseUrl, '房主顾明', 3, redactor, 'fix-host');
    stepCtx.actor = 'fix-alice';
    const aliceJoin = await joinRoomViaUi(alicePage, baseUrl, roomA.inviteCode, '调查员林晚', redactor, 'fix-alice');
    stepCtx.actor = 'fix-bob';
    const bobJoin = await joinRoomViaUi(bobPage, baseUrl, roomA.inviteCode, '调查员周衡', redactor, 'fix-bob');

    const proofs = {
      host: roomA.recoveryProof,
      alice: aliceJoin.recoveryProof,
      bob: bobJoin.recoveryProof,
    };

    stepCtx.actor = 'all';
    await waitForRoomRosterSynced(namedPages, 3);

    stepCtx.step = 'fix-pin-scenario';
    stepCtx.actor = 'fix-host';
    await pinBuiltInScenario(hostPage, [alicePage, bobPage]);

    stepCtx.step = 'fix-ready-sync';
    stepCtx.actor = 'all';
    await toggleReadyAndSyncAll(lane, 'fix-ready-sync', namedPages, redactor);

    const bgHost = 'PRIVATE_BG_HOST_911 仅档案员自知';
    const bgAlice = 'PRIVATE_BG_ALICE_912 仅记者自知';
    const bgBob = 'PRIVATE_BG_BOB_913 仅技师自知';
    redactor.register(bgHost);
    redactor.register(bgAlice);
    redactor.register(bgBob);

    stepCtx.step = 'fix-char-setup-host';
    stepCtx.actor = 'fix-host';
    await submitValidCharacterSheet(hostPage, '档案员沈砚', bgHost, { lane, step: stepCtx.step, actorLabel: 'fix-host', redactor });
    stepCtx.step = 'fix-char-setup-alice';
    stepCtx.actor = 'fix-alice';
    await submitValidCharacterSheet(alicePage, '记者苏禾', bgAlice, { lane, step: stepCtx.step, actorLabel: 'fix-alice', redactor });
    stepCtx.step = 'fix-char-setup-bob';
    stepCtx.actor = 'fix-bob';
    await submitValidCharacterSheet(bobPage, '技师陆衡', bgBob, { lane, step: stepCtx.step, actorLabel: 'fix-bob', redactor });

    stepCtx.step = 'fix-initialize-from-sheets';
    stepCtx.actor = 'fix-host';
    const [refreshSheetsRes] = await Promise.all([
      hostPage.waitForResponse(
        (res) => res.url().endsWith('/game/characters') && res.request().method() === 'GET',
        { timeout: 15_000 },
      ),
      hostPage.locator('[data-testid="refresh-character-sheets"]').click(),
    ]);
    if (!refreshSheetsRes.ok()) {
      throw new Error(`[fix-host] GET /game/characters failed with HTTP ${refreshSheetsRes.status()}`);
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
      throw new Error(`[fix-host] POST /game/initialize-from-sheets failed with HTTP ${initRes.status()}`);
    }
    const initGame = await initRes.json();

    stepCtx.actor = 'all';
    await waitForNarrativeSynced(namedPages, {
      expectedGameRevision: initGame.revision,
      expectedBatchState: '空闲',
      expectedSceneTitle: '钟楼门厅',
    });

    // Generate real private attempt/clue state on server before AI calls to test privacy boundary.
    stepCtx.step = 'fix-private-investigation';
    stepCtx.actor = 'fix-alice';
    const [searchRes] = await Promise.all([
      alicePage.waitForResponse(
        (res) => res.url().endsWith('/game/investigation/search') && res.request().method() === 'POST',
        { timeout: 15_000 },
      ),
      alicePage.locator('[data-testid="scenario-action-inspect-logbook"]').click(),
    ]);
    if (!searchRes.ok()) {
      throw new Error(`[fix-alice] POST /game/investigation/search failed with HTTP ${searchRes.status()}`);
    }
    const searchGame = await searchRes.json();
    const fixSearchAttempt = searchGame?.scenario?.viewerLastAttempt ?? null;
    const fixSearchAttemptValid =
      Boolean(fixSearchAttempt)
      && fixSearchAttempt.actionId === 'inspect-logbook'
      && typeof fixSearchAttempt.passed === 'boolean';
    const fixAliceExpectedClueIds = fixSearchAttempt?.passed === true ? ['clue-torn-log'] : [];
    const fixSearchClueIds = Array.isArray(searchGame?.scenario?.viewerDiscoveredClues)
      ? searchGame.scenario.viewerDiscoveredClues.map((c) => c.clueId)
      : [];
    const fixSearchCluesMatchPassed = fixSearchAttemptValid && sameStringSet(fixSearchClueIds, fixAliceExpectedClueIds);
    await alicePage.locator('[data-testid="scenario-last-attempt"]').waitFor({ state: 'visible', timeout: 15_000 });
    stepCtx.actor = 'all';
    await waitForNarrativeSynced(namedPages, {
      expectedGameRevision: searchGame.revision,
      expectedBatchState: '空闲',
    });

    // 2. Save synthetic local-only credential through real UI
    stepCtx.step = 'fix-save-ai-config';
    stepCtx.actor = 'fix-host';
    await saveSyntheticAiConfig(hostPage, SYNTHETIC_FIXTURE_KEY, 'fix-host');
    const nonHostSeesAiConfig =
      (await alicePage.locator('.ai-card').count()) > 0
      || (await bobPage.locator('.ai-card').count()) > 0;
    recorder.assert(lane, 'fix-01-synthetic-config', 'Host saves synthetic credential via UI, input clears, and non-hosts have no config panel', !nonHostSeesAiConfig);

    // 3. Round 1 generation + pending observation across browsers
    stepCtx.step = 'fix-round1-declare-generate';
    stepCtx.actor = 'fix-host';
    await declarePublicAction(hostPage, '在钟楼门厅观察台灯照射范围与柜台陈设。', { useCtrlEnter: true, actorLabel: 'fix-host' });
    stepCtx.actor = 'fix-alice';
    await declarePublicAction(alicePage, '靠近门厅西侧木门倾听屋内动静。', { useCtrlEnter: false, actorLabel: 'fix-alice' });
    stepCtx.actor = 'all';
    for (const p of [hostPage, alicePage, bobPage]) {
      await waitForText(p.locator('[data-testid="narrative-batch-count"]'), '2 人已提交', 15_000);
    }
    stepCtx.actor = 'fix-host';
    await waitForCondition(
      async () => await hostPage.locator('[data-testid="narrative-generate-button"]').isEnabled(),
      'host generate button enabled',
      10_000,
    );

    // Click Generate and observe pending banner on both Host and Alice during deterministic delay.
    const [, hostPendingSeen, alicePendingSeen] = await Promise.all([
      hostPage.locator('[data-testid="narrative-generate-button"]').click(),
      hostPage.locator('[data-testid="ai-narrative-pending"]').waitFor({ state: 'visible', timeout: 5000 }).then(() => true).catch(() => false),
      alicePage.locator('[data-testid="ai-narrative-pending"]').waitFor({ state: 'visible', timeout: 5000 }).then(() => true).catch(() => false),
    ]);
    recorder.assert(
      lane,
      'fix-02-pending-state',
      'Pending indicator appears on Host and Member while completion is in flight',
      hostPendingSeen && alicePendingSeen,
      `hostPending=${hostPendingSeen}, alicePending=${alicePendingSeen}`,
    );

    // Wait for Round 1 completion across all 3 browsers.
    const round1Snapshots = [];
    for (const p of [hostPage, alicePage, bobPage]) {
      await p.locator('[data-testid="ai-narrative-entry-1"]').waitFor({ state: 'visible', timeout: 15_000 });
      await waitForText(p.locator('[data-testid="ai-narrative-sequence"]'), '序号 1', 15_000);
      await waitForText(p.locator('[data-testid="narrative-batch-state"]'), '空闲', 15_000);
      round1Snapshots.push(await readTimelineSnapshot(p));
    }
    const r1TextsMatch =
      round1Snapshots[0].items.length === 1
      && round1Snapshots.every((s) =>
        s.items.length === 1
        && s.items[0].text === round1Snapshots[0].items[0].text
        && s.items[0].hasLatestBadge
        && s.items[0].latestText === '最新');
    recorder.assert(
      lane,
      'fix-03-round1-sync',
      'Round 1 narrative syncs identically to all 3 browsers with sequence 1 and 最新 badge',
      r1TextsMatch,
    );

    // 4. Travel to 一楼电报室 (telegraph-room), verify failure + proposal rejection + manual retry (Round 2)
    stepCtx.step = 'fix-travel-telegraph';
    stepCtx.actor = 'fix-host';
    const [travelRes] = await Promise.all([
      hostPage.waitForResponse(
        (res) => res.url().endsWith('/game/investigation/travel') && res.request().method() === 'POST',
        { timeout: 15_000 },
      ),
      hostPage.locator('[data-testid="scenario-exit-foyer-to-telegraph"]').click(),
    ]);
    if (!travelRes.ok()) {
      throw new Error(`[fix-host] POST /game/investigation/travel failed with HTTP ${travelRes.status()}`);
    }
    const travelGame = await travelRes.json();
    stepCtx.actor = 'all';
    await waitForNarrativeSynced(namedPages, {
      expectedGameRevision: travelGame.revision,
      expectedBatchState: '空闲',
      expectedSceneTitle: '一楼电报室',
    });

    async function triggerGenerateExpectingStatus(expectedHttpStatus, expectedServerCode, expectedUiSubstring) {
      // Pre-arm a DOM observer so even if SignalR NarrativeChanged refreshes shortly after HTTP error,
      // we reliably record whether the safe status and guidance actually rendered in the UI.
      await hostPage.evaluate(() => {
        window.__phase5cObservedStatus = { statusText: '', hasGuidance: false };
        const capture = () => {
          const s = document.querySelector('[data-testid="ai-narrative-status"]')?.textContent?.trim() || '';
          const g = Boolean(document.querySelector('[data-testid="ai-narrative-status-guidance"]'));
          if (s) {
            window.__phase5cObservedStatus = { statusText: s, hasGuidance: g };
          }
        };
        capture();
        const obs = new MutationObserver(capture);
        obs.observe(document.body, { childList: true, subtree: true, characterData: true });
        window.__phase5cStatusObserver = obs;
      });

      const [genResponse] = await Promise.all([
        hostPage.waitForResponse(
          (r) => r.url().includes('/game/narrative/generate') && r.request().method() === 'POST',
          { timeout: 15_000 },
        ),
        hostPage.locator('[data-testid="narrative-generate-button"]').click(),
      ]);

      let serverCode = '';
      try {
        const body = await genResponse.json();
        serverCode = typeof body?.code === 'string' ? body.code : '';
      } catch {
        // Ignore non-JSON error body.
      }

      await waitForCondition(async () => {
        const observed = await hostPage.evaluate(() => window.__phase5cObservedStatus || { statusText: '', hasGuidance: false });
        return observed.statusText.includes(expectedUiSubstring);
      }, `observed UI status "${expectedUiSubstring}"`, 10_000);

      const observed = await hostPage.evaluate(() => {
        window.__phase5cStatusObserver?.disconnect();
        delete window.__phase5cStatusObserver;
        const result = window.__phase5cObservedStatus || { statusText: '', hasGuidance: false };
        delete window.__phase5cObservedStatus;
        return result;
      });

      return {
        httpStatus: genResponse.status(),
        serverCode,
        statusMatches: genResponse.status() === expectedHttpStatus && serverCode === expectedServerCode,
        uiMatched: observed.statusText.includes(expectedUiSubstring),
        hasGuidance: Boolean(observed.hasGuidance),
      };
    }

    // 4a. Deterministic 503 unavailable failure
    stepCtx.step = 'fix-failure-unavailable';
    stepCtx.actor = 'fix-host';
    await declarePublicAction(hostPage, '[FIXTURE_FAIL_UNAVAILABLE] 检查配电箱外侧线路。', { actorLabel: 'fix-host' });
    await waitForCondition(async () => await hostPage.locator('[data-testid="narrative-generate-button"]').isEnabled(), 'generate enabled for failure test', 10_000);
    const unavailableOutcome = await triggerGenerateExpectingStatus(503, 'narrative_unavailable', 'AI 守秘人叙事暂不可用');
    const seqAfterUnavailable = await hostPage.locator('[data-testid="ai-narrative-sequence"]').innerText();
    await sleep(400);
    const auditAfterUnavailable = readAuditLog(auditLogPath);
    recorder.assert(
      lane,
      'fix-04-failure-unavailable',
      'Provider error maps to 503 narrative_unavailable with safe UI guidance, preserves sequence 1, and does not auto-retry',
      unavailableOutcome.statusMatches
        && unavailableOutcome.uiMatched
        && unavailableOutcome.hasGuidance
        && seqAfterUnavailable.includes('序号 1')
        && auditAfterUnavailable.length === 2,
      `http=${unavailableOutcome.httpStatus}, code=${unavailableOutcome.serverCode}, auditCount=${auditAfterUnavailable.length}`,
    );

    // 4b. Deterministic 502 proposal validation rejection via real AiNarrativeProposalValidator
    stepCtx.step = 'fix-failure-rejected';
    stepCtx.actor = 'fix-host';
    await waitForNarrativeSynced([{ label: 'fix-host', page: hostPage }], {
      expectedGameRevision: travelGame.revision,
      expectedBatchState: '空闲',
    });
    await declarePublicAction(hostPage, '[FIXTURE_FAIL_REJECTED] 翻看桌边纸带。', { actorLabel: 'fix-host' });
    await waitForCondition(async () => await hostPage.locator('[data-testid="narrative-generate-button"]').isEnabled(), 'generate enabled for rejection test', 10_000);
    const rejectedOutcome = await triggerGenerateExpectingStatus(502, 'narrative_rejected', '模型响应未通过校验');
    const seqAfterRejected = await hostPage.locator('[data-testid="ai-narrative-sequence"]').innerText();
    recorder.assert(
      lane,
      'fix-05-failure-rejected',
      'Malformed synthetic proposal is intercepted by real proposal validator (502 narrative_rejected) without advancing sequence',
      rejectedOutcome.statusMatches && rejectedOutcome.uiMatched && rejectedOutcome.hasGuidance && seqAfterRejected.includes('序号 1'),
      `http=${rejectedOutcome.httpStatus}, code=${rejectedOutcome.serverCode}`,
    );

    // 4c. Manual retry -> Round 2 success
    stepCtx.step = 'fix-round2-retry';
    stepCtx.actor = 'all';
    await waitForNarrativeSynced(namedPages, {
      expectedGameRevision: travelGame.revision,
      expectedBatchState: '空闲',
    });
    stepCtx.actor = 'fix-host';
    await declarePublicAction(hostPage, '查看发报机长桌与顺着穿线管上行的铜线。', { actorLabel: 'fix-host' });
    stepCtx.actor = 'fix-bob';
    await declarePublicAction(bobPage, '在电报室门口警戒并留意窗外风雪。', { actorLabel: 'fix-bob' });
    for (const p of [hostPage, alicePage, bobPage]) {
      await waitForText(p.locator('[data-testid="narrative-batch-count"]'), '2 人已提交', 15_000);
    }
    await waitForCondition(async () => await hostPage.locator('[data-testid="narrative-generate-button"]').isEnabled(), 'generate enabled for round 2', 10_000);
    await hostPage.locator('[data-testid="narrative-generate-button"]').click();

    const round2Snapshots = [];
    for (const p of [hostPage, alicePage, bobPage]) {
      await p.locator('[data-testid="ai-narrative-entry-2"]').waitFor({ state: 'visible', timeout: 15_000 });
      await waitForText(p.locator('[data-testid="ai-narrative-sequence"]'), '序号 2', 15_000);
      await waitForText(p.locator('[data-testid="narrative-batch-state"]'), '空闲', 15_000);
      round2Snapshots.push(await readTimelineSnapshot(p));
    }

    const r2Valid = round2Snapshots.every((s) =>
      s.summary.includes('共 2 条公开叙事（按时间顺序）')
      && s.items.length === 2
      && s.items[0].testId === 'ai-narrative-entry-1'
      && !s.items[0].hasLatestBadge
      && s.items[1].testId === 'ai-narrative-entry-2'
      && s.items[1].hasLatestBadge
      && s.items[1].latestText === '最新'
      && s.items[0].text === round2Snapshots[0].items[0].text
      && s.items[1].text === round2Snapshots[0].items[1].text);
    const errorClearedOnHost = (await hostPage.locator('[data-testid="ai-narrative-status"]').count()) === 0;
    recorder.assert(
      lane,
      'fix-06-round2-timeline-and-latest',
      'Manual retry succeeds as Round 2: chronological timeline [1, 2], 最新 moves to #2, identical across all 3 browsers',
      r2Valid && errorClearedOnHost,
    );

    await captureSafeScreenshot(hostPage, path.join(outDir, 'screenshots', 'fix-01-round2-timeline.png'));

    // 5. Room isolation (Room B in 4th isolated browser context)
    stepCtx.step = 'fix-roomB-isolation';
    stepCtx.actor = 'fix-roomB';
    const outsiderCtx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    contexts.push(outsiderCtx);
    const outsiderPage = await outsiderCtx.newPage();
    const roomBNamed = [{ label: 'fix-roomB', page: outsiderPage }];
    namedPages.push(roomBNamed[0]);
    trackers.push(attachPageTrackers(outsiderPage, 'fix-roomB', redactor));

    await createRoomViaUi(outsiderPage, baseUrl, '隔离房主', 2, redactor, 'fix-roomB');
    await waitForCondition(
      async () => await outsiderPage.locator('[data-testid="refresh-character-sheets"]').isEnabled(),
      '[fix-roomB] character setup initial refresh finished',
      10_000,
    );
    const [roomBInitRes] = await Promise.all([
      outsiderPage.waitForResponse(
        (res) => res.url().endsWith('/game/initialize') && res.request().method() === 'POST',
        { timeout: 15_000 },
      ),
      outsiderPage.getByRole('button', { name: /初始化游戏（示例角色）/ }).click(),
    ]);
    if (!roomBInitRes.ok()) {
      throw new Error(`[fix-roomB] POST /game/initialize failed with HTTP ${roomBInitRes.status()}`);
    }
    const roomBInitGame = await roomBInitRes.json();
    await waitForNarrativeSynced(roomBNamed, {
      expectedGameRevision: roomBInitGame.revision,
      expectedBatchState: '空闲',
    });
    const roomBStartsEmpty = await outsiderPage.locator('[data-testid="ai-narrative-empty"]').isVisible();
    const roomBSeq0 = (await outsiderPage.locator('[data-testid="ai-narrative-sequence"]').innerText()).includes('序号 0');
    const crossRoomProbe = await probeNarrativeApiFromPage(
      outsiderPage,
      'GET',
      `/api/rooms/${roomA.roomId}/game/narrative`,
    );

    await saveSyntheticAiConfig(outsiderPage, SYNTHETIC_FIXTURE_KEY, 'fix-roomB');
    await declarePublicAction(outsiderPage, '在独立房间的仓库办公桌边观察窗外。', { actorLabel: 'fix-roomB' });
    await waitForCondition(async () => await outsiderPage.locator('[data-testid="narrative-generate-button"]').isEnabled(), 'roomB generate enabled', 10_000);
    await outsiderPage.locator('[data-testid="narrative-generate-button"]').click();
    await outsiderPage.locator('[data-testid="ai-narrative-entry-1"]').waitFor({ state: 'visible', timeout: 15_000 });
    const roomBText = (await outsiderPage.locator('[data-testid="ai-narrative-entry-1"] [data-testid="ai-narrative-entry-text"]').innerText()).trim();

    await sleep(300);
    const roomAAfterB = await readTimelineSnapshot(hostPage);
    const roomAUnaffected =
      roomAAfterB.seqBadge.includes('序号 2')
      && roomAAfterB.items.length === 2
      && !roomAAfterB.items.some((item) => item.text === roomBText);

    await outsiderPage.getByRole('button', { name: /关闭房间/ }).click();
    await outsiderPage.locator('#create-nickname').waitFor({ state: 'visible', timeout: 10_000 });
    await outsiderCtx.close();
    namedPages = namedPages.filter((entry) => entry.label !== 'fix-roomB');

    recorder.assert(
      lane,
      'fix-07-room-isolation',
      'Room B starts empty, receives 403 on Room A narrative GET, and Room B generation never leaks into Room A',
      roomBStartsEmpty && roomBSeq0 && crossRoomProbe.status === 403 && roomAUnaffected,
      `crossRoomStatus=${crossRoomProbe.status}`,
    );

    // 6. Sanitized fixture context audit assertions (pinned scenario, scene transition, recent history, zero private leak)
    const auditEntries = readAuditLog(auditLogPath);
    const roomASucceeded = auditEntries.filter((e) => e.outcome === 'succeeded' && e.publicScenarioId === SCENARIO_ID);
    const allCallsPrivateFree = auditEntries.every((e) =>
      e.systemAndUserOnly === true
      && e.allActorAliasesOnly === true
      && e.credentialEchoFree === true
      && e.forbiddenPrivateMarkerFree === true);

    const r1Audit = roomASucceeded[0];
    const r2Audit = roomASucceeded[1];
    recorder.assert(
      lane,
      'fix-08-context-pinned-and-history',
      'Fixture sanitized audit confirms pinned scenario, scene transition (tower-foyer -> telegraph-room), recentPublicNarrative progression, and zero private leak',
      Boolean(r1Audit && r2Audit)
        && allCallsPrivateFree
        && r1Audit.hasPublicScenario === true
        && r1Audit.hasScenarioBriefing === true
        && r1Audit.publicSceneId === 'tower-foyer'
        && r1Audit.recentNarrativeCount === 0
        && r1Audit.declarationCount === 2
        && r2Audit.hasPublicScenario === true
        && r2Audit.publicSceneId === 'telegraph-room'
        && r2Audit.recentNarrativeCount === 1
        && Array.isArray(r2Audit.recentNarrativeSequences)
        && r2Audit.recentNarrativeSequences.length === 1
        && r2Audit.recentNarrativeSequences[0] === 1,
      `roomACalls=${roomASucceeded.length}, allPrivateFree=${allCallsPrivateFree}`,
    );

    // 7. Checkpoint save -> restart fixture Kestrel -> resume Host + Members -> Round 3 generation
    stepCtx.step = 'fix-checkpoint-save';
    stepCtx.actor = 'fix-host';
    await hostPage.locator('[data-testid="checkpoint-save"]').waitFor({ state: 'visible', timeout: 10_000 });
    await hostPage.locator('[data-testid="checkpoint-save"]').click();
    await hostPage.locator('[data-testid="checkpoint-campaign-id"]').waitFor({ state: 'visible', timeout: 15_000 });
    const campaignId = (await hostPage.locator('[data-testid="checkpoint-campaign-id"]').innerText()).trim();
    recorder.assert(lane, 'fix-09-checkpoint-save', 'Host saves campaign checkpoint to temporary SQLite', Boolean(campaignId));

    // Restart ONLY owned fixture Kestrel against the same SQLite database and loopback port.
    stepCtx.step = 'fix-kestrel-restart-and-reload';
    stepCtx.actor = 'runner';
    await registry.stopProcess(kestrelProc);
    kestrelProc = await startKestrelFromDll({
      name: 'kestrel-fixture-restarted',
      dllPath: isolated.dllPath,
      cwd: isolated.dstApiDir,
      apiPort,
      sqlitePath,
      extraEnv: fixtureEnv,
      registry,
    });

    for (const p of [hostPage, alicePage, bobPage]) {
      await p.reload({ waitUntil: 'domcontentloaded' });
      await p.locator('[data-testid="resume-campaign-form"]').waitFor({ state: 'visible', timeout: 15_000 });
    }

    async function resumeViaUi(page, role, proof, actorLabel) {
      // Wait for initial post-restart restoreRoom() probe to finish (busy=false) before filling fields.
      await waitForCondition(
        async () => await page.locator('#campaign-id').isEnabled(),
        `[${actorLabel}] resume form inputs enabled for ${role}`,
        15_000,
      );
      await page.locator(role === 'host' ? '[data-testid="recovery-role-host"]' : '[data-testid="recovery-role-player"]').check();
      await page.locator('#campaign-id').fill(campaignId);
      await page.locator('#recovery-proof').fill(proof);
      await waitForCondition(
        async () => await page.locator('[data-testid="resume-submit"]').isEnabled(),
        `[${actorLabel}] resume-submit enabled for ${role}`,
        15_000,
      );
      const [res] = await Promise.all([
        page.waitForResponse((r) => r.url().includes(`/api/campaigns/${campaignId}/resume`) && r.request().method() === 'POST', {
          timeout: 15_000,
        }),
        page.locator('[data-testid="resume-submit"]').click(),
      ]);
      if (!res.ok()) {
        throw new Error(`[${actorLabel}] POST /api/campaigns/{id}/resume failed for ${role} with HTTP ${res.status()}`);
      }
      const resumedPayload = await res.json();
      if (resumedPayload?.playerSessionToken) redactor.register(resumedPayload.playerSessionToken);
      if (resumedPayload?.recoveryProof) redactor.register(resumedPayload.recoveryProof);

      const newRecoveryProof = typeof resumedPayload?.recoveryProof === 'string' ? resumedPayload.recoveryProof : '';
      const apiRoomIdMatched = resumedPayload?.room?.roomId === roomA.roomId;
      const apiInviteCodeEmpty = resumedPayload?.room?.inviteCode === '';
      const apiRoleMatched = role === 'host'
        ? resumedPayload?.room?.hostPlayerId === resumedPayload?.playerId
        : resumedPayload?.room?.hostPlayerId !== resumedPayload?.playerId;
      const proofRotated =
        RECOVERY_PROOF_PATTERN.test(newRecoveryProof)
        && newRecoveryProof !== proof;

      // Restored rooms intentionally have an empty inviteCode (RoomSnapshotMapper fallback ""),
      // so LobbyView's <h1>{{ room.inviteCode }}</h1> is 0px tall; wait on lobby-header, room-id, and current player instead.
      await page.locator('header.lobby-header').waitFor({ state: 'visible', timeout: 15_000 });
      await waitForText(page.locator('header.lobby-header .room-id'), roomA.roomId, 15_000);
      await page.locator('.player-list li.current').waitFor({ state: 'visible', timeout: 15_000 });

      const domInviteCodeEmpty = ((await page.locator('header.lobby-header h1').textContent()) || '').trim() === '';
      const currentPlayerName = ((await page.locator('.player-list li.current .player-name').textContent()) || '').trim();
      const domRoleMatched = role === 'host'
        ? currentPlayerName.includes('房主')
        : !currentPlayerName.includes('房主');

      await page.locator('[data-testid="recovery-proof-card"]').waitFor({ state: 'visible', timeout: 10_000 });
      await page.locator('[data-testid="recovery-proof-rotated-badge"]').waitFor({ state: 'visible', timeout: 10_000 });
      const badgeText = ((await page.locator('[data-testid="recovery-proof-rotated-badge"]').textContent()) || '').trim();
      const rotatedNoticeVisible = await page.locator('[data-testid="recovery-proof-rotated-notice"]').isVisible().catch(() => false);
      const rotatedBadge = badgeText.includes('已更换新凭证') && rotatedNoticeVisible;
      await clearRecoveryProofIfPresent(page);

      await waitForText(page.locator('header.lobby-header .status-pill'), '已连接', 15_000);
      await waitForText(page.locator('.player-list li.current .player-state'), '在线', 15_000);
      await waitForText(page.locator('[data-testid="scenario-current-title"]'), '一楼电报室', 15_000);
      await waitForText(page.locator('[data-testid="ai-narrative-sequence"]'), '序号 2', 15_000);

      const checks = {
        apiRoomIdMatched,
        apiInviteCodeEmpty,
        domInviteCodeEmpty,
        apiRoleMatched,
        domRoleMatched,
        rotatedBadge,
        proofRotated,
      };
      return {
        allOk: Object.values(checks).every(Boolean),
        checks,
        rotatedBadge,
        proofRotated,
        newRecoveryProof,
      };
    }

    stepCtx.step = 'fix-resume-host';
    stepCtx.actor = 'fix-host';
    const hostResume = await resumeViaUi(hostPage, 'host', proofs.host, 'fix-host');
    stepCtx.step = 'fix-resume-alice';
    stepCtx.actor = 'fix-alice';
    const aliceResume = await resumeViaUi(alicePage, 'player', proofs.alice, 'fix-alice');
    stepCtx.step = 'fix-resume-bob';
    stepCtx.actor = 'fix-bob';
    const bobResume = await resumeViaUi(bobPage, 'player', proofs.bob, 'fix-bob');

    stepCtx.step = 'fix-resume-sync';
    stepCtx.actor = 'all';
    await waitForRoomRosterSynced(namedPages, 3);
    await waitForNarrativeSynced(namedPages, {
      expectedBatchState: '空闲',
      expectedSceneTitle: '一楼电报室',
    });

    const postResumeCredCleared = (await hostPage.locator('.ai-card .credential-state strong').innerText()).includes('未配置');
    const postResumeNonHostNoAiCard =
      (await alicePage.locator('.ai-card').count()) === 0
      && (await bobPage.locator('.ai-card').count()) === 0;
    const postResumeSnapshots = await Promise.all([hostPage, alicePage, bobPage].map(readTimelineSnapshot));
    const postResumeHistoryIntact = postResumeSnapshots.every((s) =>
      s.seqBadge.includes('序号 2')
      && s.items.length === 2
      && s.items[0].text === round2Snapshots[0].items[0].text
      && s.items[1].text === round2Snapshots[0].items[1].text);
    const postResumeHpCounts = await Promise.all([hostPage, alicePage, bobPage].map((p) => p.locator('[data-testid="character-health"]').count()));
    const postResumeHpIsolated = postResumeHpCounts.every((c) => c === 1);

    const fix10Passed =
      hostResume.allOk
      && aliceResume.allOk
      && bobResume.allOk
      && postResumeCredCleared
      && postResumeNonHostNoAiCard
      && postResumeHistoryIntact
      && postResumeHpIsolated;
    const fix10Details = fix10Passed
      ? 'allResumed=true, inviteCodeEmpty=true, rotatedProofs=true, credCleared=true, historyIntact=true'
      : `host=${JSON.stringify(hostResume.checks)}, alice=${JSON.stringify(aliceResume.checks)}, bob=${JSON.stringify(bobResume.checks)}, credCleared=${postResumeCredCleared}, nonHostNoAiCard=${postResumeNonHostNoAiCard}, historyIntact=${postResumeHistoryIntact}, hpIsolated=${postResumeHpIsolated}`;

    recorder.assert(
      lane,
      'fix-10-checkpoint-resume',
      'After Kestrel restart, Host + Members resume with rotated proofs, restored scene & 2-entry narrative history, omitted provider key, and intact HP isolation',
      fix10Passed,
      fix10Details,
    );

    // Re-save synthetic key and run Round 3 to prove restored history feeds into Phase 5A AI context.
    stepCtx.step = 'fix-round3-post-recovery';
    stepCtx.actor = 'fix-host';
    await saveSyntheticAiConfig(hostPage, SYNTHETIC_FIXTURE_KEY, 'fix-host');
    stepCtx.actor = 'fix-alice';
    await declarePublicAction(alicePage, '整理电报室桌面的发报记录并确认门厅方向。', { actorLabel: 'fix-alice' });
    stepCtx.actor = 'fix-host';
    await waitForCondition(async () => await hostPage.locator('[data-testid="narrative-generate-button"]').isEnabled(), 'round 3 generate enabled', 10_000);
    await hostPage.locator('[data-testid="narrative-generate-button"]').click();

    stepCtx.actor = 'all';
    const round3Snapshots = [];
    for (const p of [hostPage, alicePage, bobPage]) {
      await p.locator('[data-testid="ai-narrative-entry-3"]').waitFor({ state: 'visible', timeout: 15_000 });
      await waitForText(p.locator('[data-testid="ai-narrative-sequence"]'), '序号 3', 15_000);
      round3Snapshots.push(await readTimelineSnapshot(p));
    }

    const auditAfterR3 = readAuditLog(auditLogPath);
    const roomASucceededAfterR3 = auditAfterR3.filter((e) => e.outcome === 'succeeded' && e.publicScenarioId === SCENARIO_ID);
    const r3Audit = roomASucceededAfterR3[roomASucceededAfterR3.length - 1];
    const r3HistoryFedIntoContext =
      Boolean(r3Audit)
      && r3Audit.publicSceneId === 'telegraph-room'
      && r3Audit.recentNarrativeCount === 2
      && Array.isArray(r3Audit.recentNarrativeSequences)
      && r3Audit.recentNarrativeSequences.join(',') === '1,2'
      && r3Audit.forbiddenPrivateMarkerFree === true
      && r3Audit.credentialEchoFree === true;

    const r3UiValid = round3Snapshots.every((s) =>
      s.items.length === 3
      && !s.items[1].hasLatestBadge
      && s.items[2].hasLatestBadge
      && s.items[2].latestText === '最新');

    recorder.assert(
      lane,
      'fix-11-post-recovery-round3',
      'Post-recovery Round 3 advances timeline to 序号 3 and feeds restored [1, 2] history into AI context without private leak',
      r3UiValid && r3HistoryFedIntoContext,
    );

    await captureSafeScreenshot(hostPage, path.join(outDir, 'screenshots', 'fix-02-post-recovery-round3.png'));

    // Final DOM + authoritative viewer API privacy check across all 3 browsers:
    // - No keeper-only secrets, no synthetic API key, no original/rotated recovery proofs, no cross-player background leaks
    // - Owner-authorized clues (Alice if inspect-logbook passed) allowed strictly inside Alice's own clue panel, never in public narrative or other viewers
    // - Gateway audit remains strictly private-free across all calls including post-resume Round 3
    stepCtx.step = 'fix-final-dom-privacy-and-close';
    stepCtx.actor = 'all';
    const runtimeSecretMarkers = [
      SYNTHETIC_FIXTURE_KEY,
      proofs.host,
      proofs.alice,
      proofs.bob,
      hostResume.newRecoveryProof,
      aliceResume.newRecoveryProof,
      bobResume.newRecoveryProof,
    ].filter(Boolean);
    const allFixPrivateBgs = [bgHost, bgAlice, bgBob];
    const [fixHostFinal, fixAliceFinal, fixBobFinal] = await Promise.all([
      auditViewerProjectionAndPrivacy({
        page: hostPage,
        roomId: roomA.roomId,
        expectLastAttempt: false,
        otherPrivateBackgrounds: [bgAlice, bgBob],
        extraForbiddenDomMarkers: runtimeSecretMarkers,
        checkNarrativeClean: true,
        allPrivateBackgrounds: allFixPrivateBgs,
      }),
      auditViewerProjectionAndPrivacy({
        page: alicePage,
        roomId: roomA.roomId,
        expectLastAttempt: true,
        expectedActionId: 'inspect-logbook',
        expectedPassed: fixSearchAttempt?.passed ?? null,
        expectedAuthorizedClueIds: fixAliceExpectedClueIds,
        otherPrivateBackgrounds: [bgHost, bgBob],
        extraForbiddenDomMarkers: runtimeSecretMarkers,
        checkNarrativeClean: true,
        allPrivateBackgrounds: allFixPrivateBgs,
      }),
      auditViewerProjectionAndPrivacy({
        page: bobPage,
        roomId: roomA.roomId,
        expectLastAttempt: false,
        otherPrivateBackgrounds: [bgHost, bgAlice],
        extraForbiddenDomMarkers: runtimeSecretMarkers,
        checkNarrativeClean: true,
        allPrivateBackgrounds: allFixPrivateBgs,
      }),
    ]);
    const allGatewayPrivateFree =
      auditAfterR3.length > 0
      && auditAfterR3.every((e) =>
        e.systemAndUserOnly === true
        && e.allActorAliasesOnly === true
        && e.credentialEchoFree === true
        && e.forbiddenPrivateMarkerFree === true);

    const finalDomClean =
      fixSearchAttemptValid
      && fixSearchCluesMatchPassed
      && fixHostFinal.allOk
      && fixAliceFinal.allOk
      && fixBobFinal.allOk
      && allGatewayPrivateFree;
    const finalDomDetails = finalDomClean
      ? `alicePassed=${fixSearchAttempt?.passed}, aliceClueCount=${fixAliceFinal.authorizedClueCount}, allGatewayPrivateFree=${allGatewayPrivateFree}`
      : `searchAttemptValid=${fixSearchAttemptValid}, searchCluesMatchPassed=${fixSearchCluesMatchPassed}, allGatewayPrivateFree=${allGatewayPrivateFree}; ${formatViewerAuditDetails({
        host: fixHostFinal,
        alice: fixAliceFinal,
        bob: fixBobFinal,
      })}`;

    recorder.assert(
      lane,
      'fix-12-no-dom-secret-leak',
      'No server secrets, synthetic API key, or recovery proofs appear in any browser DOM',
      finalDomClean,
      finalDomDetails,
    );

    // Host closes Room A
    stepCtx.actor = 'fix-host';
    await hostPage.getByRole('button', { name: /关闭房间/ }).click();
    for (const p of [hostPage, alicePage, bobPage]) {
      await p.locator('#create-nickname').waitFor({ state: 'visible', timeout: 15_000 });
    }

    const allPageErrors = trackers.flatMap((t) => t.pageErrors);
    recorder.assert(
      lane,
      'fix-13-no-pageerrors',
      'Zero uncaught browser page errors during fixture lane',
      allPageErrors.length === 0,
      allPageErrors.length > 0 ? allPageErrors.join(' | ') : '0 pageerrors',
    );

    return {
      status: 'PASS',
      sanitizedAuditEntries: auditAfterR3,
      pageErrors: allPageErrors,
    };
  } catch (err) {
    throw await enrichStepError(lane, stepCtx.step, stepCtx.actor, err, namedPages, redactor);
  } finally {
    for (const ctx of contexts) {
      await ctx.close().catch(() => {});
    }
    await registry.stopProcess(viteProc);
    await registry.stopProcess(kestrelProc);
  }
}

function readAuditLog(filePath) {
  if (!fs.existsSync(filePath)) return [];
  return fs
    .readFileSync(filePath, 'utf8')
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter(Boolean)
    .map((line) => JSON.parse(line));
}

async function main() {
  const args = parseCliArgs(process.argv.slice(2));
  if (args.help) {
    printHelp();
    process.exit(0);
  }

  const repoRoot = resolveRepoRoot();
  const stamp = makeTimestamp();
  const outDir = args.outDir
    ? path.resolve(args.outDir)
    : path.join(process.env.LOCALAPPDATA || process.env.TEMP || path.resolve('.'), 'trpg-phase5c-runs', stamp);
  fs.mkdirSync(outDir, { recursive: true });

  if (!fs.existsSync(args.chromePath)) {
    throw new Error(`Chrome executable not found: ${args.chromePath}`);
  }

  const playwright = loadPlaywright(args.playwrightPath);
  const { chromium } = playwright;
  if (!chromium) {
    throw new Error(`Loaded Playwright module from "${args.playwrightPath}" does not export chromium.`);
  }

  const redactor = new Redactor();
  const recorder = new AssertionRecorder(redactor);
  const registry = new ManagedProcessRegistry(redactor);
  const tempRoot = createTempWorkDir('trpg-phase5c-');

  let shuttingDown = false;
  const cleanupAll = async () => {
    if (shuttingDown) return;
    shuttingDown = true;
    await registry.stopAll();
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
    laneSelection: args.lane,
    repoRoot,
    outDir,
    lanes: {},
    assertions: [],
    summary: null,
  };

  let browser = null;
  let exitCode = 0;

  try {
    browser = await chromium.launch({
      executablePath: args.chromePath,
      headless: !args.headed,
      args: ['--no-first-run', '--no-default-browser-check'],
    });

    if (args.lane === 'all' || args.lane === 'production') {
      try {
        report.lanes.production = await runProductionLane({
          browser,
          repoRoot,
          outDir,
          tempRoot: path.join(tempRoot, 'prod'),
          registry,
          recorder,
          redactor,
        });
      } catch (err) {
        const msg = redactor.sanitize(err instanceof Error ? err.message : String(err));
        recorder.record('production', 'prod-fatal', 'Production smoke lane aborted with error', false, msg);
        report.lanes.production = { status: 'FAIL', error: msg };
        exitCode = 1;
      }
    }

    if (args.lane === 'all' || args.lane === 'fixture') {
      try {
        const fixtureResult = await runFixtureLane({
          browser,
          repoRoot,
          outDir,
          tempRoot: path.join(tempRoot, 'fixture'),
          fixtureDelayMs: args.fixtureDelayMs,
          registry,
          recorder,
          redactor,
        });
        report.lanes.fixture = fixtureResult;
        if (fixtureResult.status !== 'PASS') {
          exitCode = 1;
        }
      } catch (err) {
        const msg = redactor.sanitize(err instanceof Error ? err.message : String(err));
        recorder.record('fixture', 'fix-fatal', 'Fixture lane aborted with error', false, msg);
        report.lanes.fixture = { status: 'FAIL', error: msg };
        exitCode = 1;
      }
    }
  } finally {
    if (browser) {
      await browser.close().catch(() => {});
    }
    await cleanupAll();
  }

  report.finishedAt = new Date().toISOString();
  report.assertions = recorder.records;
  report.summary = recorder.summary();
  if (report.summary.failed > 0 || report.summary.total === 0) {
    exitCode = 1;
  }

  const reportPath = path.join(outDir, 'summary.json');
  fs.writeFileSync(reportPath, JSON.stringify(report, null, 2), 'utf8');

  console.log('\n=== Phase 5C Browser Acceptance Summary ===');
  console.log(`Assertions: ${report.summary.passed} PASS / ${report.summary.failed} FAIL (total ${report.summary.total})`);
  console.log(`Lanes: ${Object.entries(report.lanes).map(([k, v]) => `${k}=${v.status}`).join(', ')}`);
  console.log(`Report: ${reportPath}`);
  process.exit(exitCode);
}

main().catch((err) => {
  console.error(`Phase 5C runner error: ${err instanceof Error ? err.message : String(err)}`);
  process.exit(1);
});

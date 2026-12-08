import fs from 'node:fs';
import { sleep } from '../../phase5c/lib/runtime.mjs';

export const SCENARIO_ID = 'clocktower-bell-case';
export const SCENARIO_VERSION = 1;
export const RECOVERY_PROOF_PATTERN = /^[0-9a-f]{32}\.[0-9a-f]{32}\.[0-9a-f]{64}$/;

export const KEEPER_ONLY_SECRETS = [
  '【仅服务端秘密】',
  '林澄撕去三日前',
  '蓝墨水压痕',
  '私下替走私商',
  '搬运沉重木箱上楼',
  '走私电报线路败露',
];

export const DISCOVERABLE_CLUE_CATALOG = {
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

export const ALL_DISCOVERABLE_CLUE_MARKERS = Object.values(DISCOVERABLE_CLUE_CATALOG)
  .flatMap((entry) => entry.markers);

export function attachPageTrackers(page, label, redactor) {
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

export async function waitForText(locator, expectedSubstring, timeout = 15_000) {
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

export async function waitForCondition(fn, description, timeout = 15_000) {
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

export async function clearRecoveryProofIfPresent(page) {
  const card = page.locator('[data-testid="recovery-proof-card"]');
  if (await card.isVisible().catch(() => false)) {
    const clearBtn = page.locator('[data-testid="recovery-proof-clear"]');
    await clearBtn.click();
    await card.waitFor({ state: 'detached', timeout: 5000 });
  }
}

export async function readSafePageState(page) {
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

    const generateBtn = document.querySelector('[data-testid="narrative-generate-button"]');
    const narrativePanel = document.querySelector('[data-testid="narrative-batch-panel"]');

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

export async function collectSafeUiDiagnostics(namedPages, redactor) {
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

export async function enrichStepError(lane, step, actor, err, namedPages, redactor) {
  if (err && typeof err === 'object' && err.phase6aDiagnosticAttached) {
    return err;
  }
  const baseMsg = redactor.sanitize(err instanceof Error ? err.message : String(err));
  const diag = namedPages && namedPages.length > 0
    ? await collectSafeUiDiagnostics(namedPages, redactor)
    : 'none';
  const wrapped = new Error(`[${lane}][step=${step}][actor=${actor}] ${baseMsg} | uiState: ${diag}`);
  wrapped.phase6aDiagnosticAttached = true;
  return wrapped;
}

export async function createRoomViaUi(page, baseUrl, nickname, maxPlayers, redactor, actorLabel = 'host') {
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

export async function joinRoomViaUi(page, baseUrl, inviteCode, nickname, redactor, actorLabel = 'member') {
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
  await waitForText(page.locator('.player-list li.current .player-state'), '在线', 15_000);
  await clearRecoveryProofIfPresent(page);

  return {
    recoveryProof: payload?.recoveryProof || '',
  };
}

export async function waitForRoomRosterSynced(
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

export async function toggleReadyAndSyncAll(lane, step, namedPages, redactor) {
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
      await waitForCondition(async () => await readyBtn.isEnabled(), `[${label}] ready button settled`, 10_000);
    } catch (err) {
      throw await enrichStepError(lane, step, label, err, namedPages, redactor);
    }
  }

  await waitForRoomRosterSynced(namedPages, namedPages.length, {
    requireAllReady: true,
    minRoomRevision: maxRevision,
    timeout: 15_000,
  });
}

export async function waitForNarrativeSynced(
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

export async function submitValidCharacterSheet(page, characterName, privateBackground, { actorLabel = 'unknown' } = {}) {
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
    throw new Error(`[${actorLabel}] POST /game/characters/submit failed with HTTP ${submitRes.status()}`);
  }

  await waitForCondition(async () => {
    if (await page.locator('[data-testid="server-errors"]').isVisible().catch(() => false)) {
      const errText = await page.locator('[data-testid="server-errors"]').innerText();
      throw new Error(`[${actorLabel}] Character validation rejected: ${errText}`);
    }
    return page.locator('[data-testid="own-sheet-summary"]').isVisible().catch(() => false);
  }, `own-sheet-summary for ${characterName}`, 15_000);
}

export async function pinBuiltInScenario(hostPage, memberPages) {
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

export async function saveSyntheticAiConfig(hostPage, syntheticKey, actorLabel = 'host') {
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
  const narrativePanel = hostPage.locator('[data-testid="narrative-batch-panel"]');
  if (await narrativePanel.isVisible().catch(() => false)) {
    await waitForCondition(
      async () => (await narrativePanel.getAttribute('aria-busy')) === 'false',
      `[${actorLabel}] narrative panel settled after saving AI config`,
      10_000,
    );
  }
}

export async function declarePublicAction(page, text, { useCtrlEnter = false, actorLabel = 'unknown' } = {}) {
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
    throw new Error(`[${actorLabel}] POST /game/narrative/declare failed with HTTP ${declareRes.status()}`);
  }
  await page.locator('[data-testid="narrative-batch-submitted"]').waitFor({ state: 'visible', timeout: 15_000 });
}

export async function attemptScenarioInvestigation(page, actionId, namedPages, actorLabel = 'player') {
  const btn = page.locator(`[data-testid="scenario-action-${actionId}"]`);
  await btn.waitFor({ state: 'visible', timeout: 15_000 });
  await waitForCondition(async () => await btn.isEnabled(), `[${actorLabel}] action ${actionId} enabled`, 10_000);
  const [searchRes] = await Promise.all([
    page.waitForResponse(
      (res) => res.url().endsWith('/game/investigation/search') && res.request().method() === 'POST',
      { timeout: 15_000 },
    ),
    btn.click(),
  ]);
  if (!searchRes.ok()) {
    throw new Error(`[${actorLabel}] POST /game/investigation/search (${actionId}) failed with HTTP ${searchRes.status()}`);
  }
  const game = await searchRes.json();
  const attempt = game?.scenario?.viewerLastAttempt ?? null;
  const discoveredClueIds = Array.isArray(game?.scenario?.viewerDiscoveredClues)
    ? game.scenario.viewerDiscoveredClues.map((c) => c.clueId)
    : [];
  await page.locator('[data-testid="scenario-last-attempt"]').waitFor({ state: 'visible', timeout: 15_000 });
  await waitForNarrativeSynced(namedPages, {
    expectedGameRevision: game.revision,
    expectedBatchState: '空闲',
  });
  return {
    gameRevision: game.revision,
    actionId,
    passed: Boolean(attempt?.passed),
    discoveredClueIds,
  };
}

export async function travelScenarioExit(hostPage, exitId, expectedSceneTitle, namedPages, actorLabel = 'host') {
  const btn = hostPage.locator(`[data-testid="scenario-exit-${exitId}"]`);
  await btn.waitFor({ state: 'visible', timeout: 15_000 });
  await waitForCondition(async () => await btn.isEnabled(), `[${actorLabel}] exit ${exitId} enabled`, 10_000);
  const [travelRes] = await Promise.all([
    hostPage.waitForResponse(
      (res) => res.url().endsWith('/game/investigation/travel') && res.request().method() === 'POST',
      { timeout: 15_000 },
    ),
    btn.click(),
  ]);
  if (!travelRes.ok()) {
    throw new Error(`[${actorLabel}] POST /game/investigation/travel (${exitId}) failed with HTTP ${travelRes.status()}`);
  }
  const travelGame = await travelRes.json();
  await waitForNarrativeSynced(namedPages, {
    expectedGameRevision: travelGame.revision,
    expectedBatchState: '空闲',
    expectedSceneTitle,
  });
  return travelGame;
}

export async function saveCheckpointViaUi(hostPage, { refreshFirst = false, expectedRevision = null, actorLabel = 'host' } = {}) {
  const panel = hostPage.locator('[data-testid="host-checkpoint-panel"]');
  await panel.waitFor({ state: 'visible', timeout: 15_000 });

  if (refreshFirst) {
    const refreshBtn = hostPage.locator('[data-testid="checkpoint-refresh"]');
    await waitForCondition(async () => await refreshBtn.isEnabled(), `[${actorLabel}] checkpoint-refresh enabled`, 10_000);
    const [refreshRes] = await Promise.all([
      hostPage.waitForResponse(
        (res) => res.url().includes('/checkpoint') && res.request().method() === 'GET',
        { timeout: 15_000 },
      ),
      refreshBtn.click(),
    ]);
    if (!refreshRes.ok()) {
      throw new Error(`[${actorLabel}] GET /checkpoint failed with HTTP ${refreshRes.status()}`);
    }
  }

  const saveBtn = hostPage.locator('[data-testid="checkpoint-save"]');
  await saveBtn.waitFor({ state: 'visible', timeout: 15_000 });
  await waitForCondition(async () => await saveBtn.isEnabled(), `[${actorLabel}] checkpoint-save enabled`, 10_000);

  const [saveRes] = await Promise.all([
    hostPage.waitForResponse(
      (res) => res.url().includes('/checkpoint') && res.request().method() === 'POST',
      { timeout: 15_000 },
    ),
    saveBtn.click(),
  ]);
  if (!saveRes.ok()) {
    throw new Error(`[${actorLabel}] POST /checkpoint failed with HTTP ${saveRes.status()}`);
  }
  const receipt = await saveRes.json();
  await hostPage.locator('[data-testid="checkpoint-campaign-id"]').waitFor({ state: 'visible', timeout: 15_000 });
  await waitForText(panel, `最近存档：第 ${receipt.checkpointRevision} 版`, 15_000);

  if (expectedRevision !== null && receipt.checkpointRevision !== expectedRevision) {
    throw new Error(
      `[${actorLabel}] Unexpected checkpoint revision: expected ${expectedRevision}, got ${receipt.checkpointRevision}`,
    );
  }
  return receipt;
}

export async function resumeViaUi(
  page,
  { campaignId, roomId, role, proof, expectedSceneTitle, expectedSequence, actorLabel, redactor },
) {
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
  const apiRoomIdMatched = resumedPayload?.room?.roomId === roomId;
  const apiInviteCodeEmpty = resumedPayload?.room?.inviteCode === '';
  const apiRoleMatched = role === 'host'
    ? resumedPayload?.room?.hostPlayerId === resumedPayload?.playerId
    : resumedPayload?.room?.hostPlayerId !== resumedPayload?.playerId;
  const proofRotated = RECOVERY_PROOF_PATTERN.test(newRecoveryProof) && newRecoveryProof !== proof;

  await page.locator('header.lobby-header').waitFor({ state: 'visible', timeout: 15_000 });
  await waitForText(page.locator('header.lobby-header .room-id'), roomId, 15_000);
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
  await waitForText(page.locator('[data-testid="scenario-current-title"]'), expectedSceneTitle, 15_000);
  await waitForText(page.locator('[data-testid="ai-narrative-sequence"]'), `序号 ${expectedSequence}`, 15_000);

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
    newRecoveryProof,
  };
}

export async function attemptRejectedResumeViaUi(
  page,
  { campaignId, role, proof, expectedServerCodes = [], expectedUiSubstring = '', actorLabel = 'actor' },
) {
  await waitForCondition(
    async () => await page.locator('#campaign-id').isEnabled(),
    `[${actorLabel}] resume form enabled for rejected test`,
    15_000,
  );
  await page.locator(role === 'host' ? '[data-testid="recovery-role-host"]' : '[data-testid="recovery-role-player"]').check();
  await page.locator('#campaign-id').fill(campaignId);
  await page.locator('#recovery-proof').fill(proof);
  await waitForCondition(
    async () => await page.locator('[data-testid="resume-submit"]').isEnabled(),
    `[${actorLabel}] resume-submit enabled for rejected test`,
    15_000,
  );

  const [res] = await Promise.all([
    page.waitForResponse((r) => r.url().includes(`/api/campaigns/${campaignId}/resume`) && r.request().method() === 'POST', {
      timeout: 15_000,
    }),
    page.locator('[data-testid="resume-submit"]').click(),
  ]);

  let serverCode = '';
  try {
    const body = await res.json();
    serverCode = typeof body?.code === 'string' ? body.code : '';
  } catch {
    // Ignore non-JSON body.
  }

  const banner = page.locator('[data-testid="home-error-banner"]');
  await banner.waitFor({ state: 'visible', timeout: 10_000 });
  const bannerText = (await banner.innerText()).trim();
  const stillOnHome = await page.locator('[data-testid="resume-campaign-form"]').isVisible();
  const proofInputCleared = (await page.locator('#recovery-proof').inputValue()) === '';

  const codeOk = expectedServerCodes.length === 0 || expectedServerCodes.includes(serverCode);
  const uiOk = !expectedUiSubstring || bannerText.includes(expectedUiSubstring);

  return {
    rejected: !res.ok() && res.status() >= 400 && res.status() < 500,
    status: res.status(),
    serverCode,
    codeOk,
    uiOk,
    stillOnHome,
    proofInputCleared,
    allOk: !res.ok() && res.status() >= 400 && res.status() < 500 && codeOk && uiOk && stillOnHome && proofInputCleared,
  };
}

export async function probeResumeApiFromPage(page, campaignId, proof) {
  return page.evaluate(async ({ cid, p }) => {
    const res = await fetch(`/api/campaigns/${encodeURIComponent(cid)}/resume`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
      body: JSON.stringify({ recoveryProof: p }),
    });
    let code = '';
    try {
      const json = await res.json();
      code = typeof json?.code === 'string' ? json.code : '';
    } catch {
      // Ignore non-JSON error body.
    }
    return { status: res.status, code };
  }, { cid: campaignId, p: proof });
}

export function mutateHexProofLastChar(proof) {
  if (!RECOVERY_PROOF_PATTERN.test(proof)) {
    throw new Error('Cannot mutate invalid recovery proof format.');
  }
  const last = proof[proof.length - 1];
  const replacement = last === '0' ? '1' : '0';
  return `${proof.slice(0, -1)}${replacement}`;
}

export async function readTimelineSnapshot(page) {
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

export function readAuditLog(filePath) {
  if (!fs.existsSync(filePath)) return [];
  return fs
    .readFileSync(filePath, 'utf8')
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter(Boolean)
    .map((line) => JSON.parse(line));
}

export async function checkDomFreeOfMarkers(page, markers) {
  return page.evaluate((list) => {
    const bodyText = document.body?.innerText || '';
    const html = document.documentElement?.outerHTML || '';
    for (const marker of list) {
      if (bodyText.includes(marker) || html.includes(marker)) {
        return false;
      }
    }
    return true;
  }, markers);
}

export function sameStringSet(actual, expected) {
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

export async function auditViewerProjectionAndPrivacy({
  page,
  roomId,
  expectLastAttempt,
  expectedActionId = null,
  expectedPassed = null,
  expectedAuthorizedClueIds = [],
  otherPrivateBackgrounds = [],
  extraForbiddenDomMarkers = [],
  checkNarrativeClean = false,
  allPrivateBackgrounds = [],
}) {
  const apiRes = await fetchViewerGameSnapshotFromPage(page, roomId);
  const apiOk = Boolean(apiRes.ok && apiRes.snapshot?.scenario);
  if (!apiOk) {
    return {
      allOk: false,
      authorizedClueCount: 0,
      checks: { apiOk: false },
    };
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

  const authorizedClueIds = Array.isArray(expectedAuthorizedClueIds) ? expectedAuthorizedClueIds : [];
  const apiAttemptOk = !expectLastAttempt
    ? apiAttempt === null
    : Boolean(apiAttempt)
      && (!expectedActionId || apiAttempt.actionId === expectedActionId)
      && typeof apiAttempt.passed === 'boolean'
      && (expectedPassed === null || apiAttempt.passed === expectedPassed);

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
  return {
    allOk: Object.values(checks).every(Boolean),
    authorizedClueCount: authorizedClueIds.length,
    checks,
  };
}

export function formatViewerAuditDetails(audits) {
  return Object.entries(audits)
    .map(([label, audit]) => {
      const failedKeys = Object.entries(audit.checks)
        .filter(([, ok]) => !ok)
        .map(([k]) => k);
      return `${label}(allOk=${audit.allOk},clues=${audit.authorizedClueCount},failed=[${failedKeys.join('|')}])`;
    })
    .join('; ');
}

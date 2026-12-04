import { describe, expect, it, vi } from 'vitest';
import { ApiClient, ApiRequestError, isTerminalSessionError } from './client';
import { RoomsApi } from './rooms';

describe('RoomsApi', () => {
  it('sends typed create and authorized ready requests', async () => {
    const fetcher = vi.fn()
      .mockResolvedValueOnce(new Response(JSON.stringify({ roomId: 'room-1' }), { status: 201 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ revision: 2 }), { status: 200 }));
    const api = new RoomsApi(new ApiClient(fetcher));

    await api.create({ nickname: 'Host', maxPlayers: 4 });
    await api.ready('room-1', 'session-token', { isReady: true });

    expect(fetcher.mock.calls[0][0]).toBe('/api/rooms');
    expect(fetcher.mock.calls[0][1]).toMatchObject({ method: 'POST' });
    expect(JSON.parse(fetcher.mock.calls[0][1].body)).toEqual({ nickname: 'Host', maxPlayers: 4 });
    expect(fetcher.mock.calls[1][1].headers).toMatchObject({ Authorization: 'Bearer session-token' });
  });

  it('gets a snapshot with the token in Authorization, never in the URL', async () => {
    const fetcher = vi.fn().mockResolvedValue(new Response(JSON.stringify({ roomId: 'room-1' }), { status: 200 }));
    const api = new RoomsApi(new ApiClient(fetcher));

    await api.getSnapshot('room-1', 'session-token');

    expect(fetcher).toHaveBeenCalledWith('/api/rooms/room-1', expect.objectContaining({
      headers: expect.objectContaining({ Authorization: 'Bearer session-token' }),
    }));
    expect(fetcher.mock.calls[0][0]).not.toContain('session-token');
  });

  it('maps HTTP failures to safe messages without exposing response text', async () => {
    const fetcher = vi.fn().mockResolvedValue(new Response('provider secret body', { status: 403 }));
    const api = new ApiClient(fetcher);

    await expect(api.request('/api/rooms/room-1')).rejects.toEqual(
      new ApiRequestError(403, 'Forbidden'),
    );
  });

  it('accepts the connection-test busy response as a sanitized result', async () => {
    const fetcher = vi.fn().mockResolvedValue(new Response(
      JSON.stringify({ success: false, code: 'TEST_BUSY' }),
      { status: 409 },
    ));
    const api = new RoomsApi(new ApiClient(fetcher));

    await expect(api.testAiConnection('room-1', 'session-token')).resolves.toMatchObject({
      success: false,
      code: 'TEST_BUSY',
    });
  });

  it('only treats identity failures as terminal session errors', () => {
    expect(isTerminalSessionError(new ApiRequestError(404, 'Room not found'))).toBe(true);
    expect(isTerminalSessionError(new ApiRequestError(503, 'Server unavailable'))).toBe(false);
    expect(isTerminalSessionError(new TypeError('network'))).toBe(false);
  });

  it('sends only characterId and checkKey for a game check', async () => {
    const fetcher = vi.fn(async (_input: RequestInfo | URL, _init?: RequestInit) => new Response(
      JSON.stringify({ snapshot: {}, check: {} }),
      { status: 200, headers: { 'Content-Type': 'application/json' } },
    ));
    const api = new RoomsApi(new ApiClient(fetcher));

    await api.resolveCheck('room-1', 'session-token', {
      characterId: 'character-1',
      checkKey: 'spotHidden',
    });

    const body = JSON.parse(String(fetcher.mock.calls[0][1]?.body));
    expect(body).toEqual({ characterId: 'character-1', checkKey: 'spotHidden' });
    expect(body).not.toHaveProperty('roll');
    expect(body).not.toHaveProperty('target');
  });

  it('sends only expectedGameRevision actorCharacterId and projected target for melee attack', async () => {
    const fetcher = vi.fn().mockResolvedValue(new Response(JSON.stringify({ revision: 2 }), { status: 200 }));
    const api = new RoomsApi(new ApiClient(fetcher));

    await api.meleeAttack('room-1', 'session-token', {
      expectedGameRevision: 1,
      actorCharacterId: 'character-guid',
      targetParticipantId: 'opponent:0',
    });

    expect(fetcher).toHaveBeenCalledWith('/api/rooms/room-1/game/combat/melee-attack', expect.objectContaining({
      method: 'POST', headers: expect.objectContaining({ Authorization: 'Bearer session-token' }),
    }));
    const body = JSON.parse(String(fetcher.mock.calls[0][1]?.body));
    expect(body).toEqual({ expectedGameRevision: 1, actorCharacterId: 'character-guid', targetParticipantId: 'opponent:0' });
    expect(body).not.toMatchObject({ playerId: expect.anything(), roll: expect.anything(), targetStats: expect.anything(), policy: expect.anything(), damage: expect.anything(), hp: expect.anything(), nextActor: expect.anything(), round: expect.anything() });
  });

  it('sends only expectedGameRevision exchangeId and projected response for respond', async () => {
    const fetcher = vi.fn().mockResolvedValue(new Response(JSON.stringify({ revision: 2 }), { status: 200 }));
    const api = new RoomsApi(new ApiClient(fetcher));

    await api.respondToCombat('room-1', 'session-token', { expectedGameRevision: 1, exchangeId: 'exchange-1', response: 'dodge' });

    expect(fetcher.mock.calls[0][0]).toBe('/api/rooms/room-1/game/combat/respond');
    expect(JSON.parse(String(fetcher.mock.calls[0][1]?.body))).toEqual({ expectedGameRevision: 1, exchangeId: 'exchange-1', response: 'dodge' });
  });

  it('sends only expectedGameRevision and actorCharacterId for pass', async () => {
    const fetcher = vi.fn().mockResolvedValue(new Response(JSON.stringify({ revision: 2 }), { status: 200 }));
    const api = new RoomsApi(new ApiClient(fetcher));

    await api.passCombatTurn('room-1', 'session-token', { expectedGameRevision: 1, actorCharacterId: 'character-guid' });

    expect(fetcher.mock.calls[0][0]).toBe('/api/rooms/room-1/game/combat/pass');
    expect(JSON.parse(String(fetcher.mock.calls[0][1]?.body))).toEqual({ expectedGameRevision: 1, actorCharacterId: 'character-guid' });
  });

  it('keeps bearer token out of URL and JSON bodies for all combat intents', async () => {
    const fetcher = vi.fn().mockImplementation(() => new Response(JSON.stringify({ revision: 2 }), { status: 200 }));
    const api = new RoomsApi(new ApiClient(fetcher));

    await api.meleeAttack('room-1', 'session-token', { expectedGameRevision: 1, actorCharacterId: 'character-guid', targetParticipantId: 'opponent:0' });
    await api.respondToCombat('room-1', 'session-token', { expectedGameRevision: 1, exchangeId: 'exchange-1', response: 'fight_back' });
    await api.passCombatTurn('room-1', 'session-token', { expectedGameRevision: 1, actorCharacterId: 'character-guid' });

    for (const [url, init] of fetcher.mock.calls) {
      expect(String(url)).not.toContain('session-token');
      expect(String(init?.body)).not.toContain('session-token');
      expect(init?.headers).toMatchObject({ Authorization: 'Bearer session-token' });
    }
  });

  it('preserves sanitized structured stale code and current revision without response text', async () => {
    const fetcher = vi.fn().mockResolvedValue(new Response(
      JSON.stringify({ code: 'stale_game_revision', currentGameRevision: 9, detail: 'provider secret body' }),
      { status: 409 },
    ));
    const api = new ApiClient(fetcher);

    let error: unknown;
    try {
      await api.request('/api/rooms/room-1');
    } catch (caught) {
      error = caught;
    }

    expect(error).toMatchObject({ status: 409, safeCode: 'Room unavailable', serverCode: 'stale_game_revision', currentGameRevision: 9 });
    expect(Object.keys(error as ApiRequestError).sort()).toEqual(['currentGameRevision', 'name', 'safeCode', 'serverCode', 'status']);
    expect((error as ApiRequestError).message).toBe('Room unavailable');
    expect(error).not.toHaveProperty('detail');
    expect(error).not.toHaveProperty('rawBody');
    expect(JSON.stringify(error)).not.toContain('provider secret body');
  });

  it.each([
    [503, 'request_in_progress'],
    [500, 'combat_consistency_failure'],
  ] as const)('preserves the allowlisted Combat Start response %s %s', async (status, code) => {
    const fetcher = vi.fn().mockResolvedValue(new Response(
      JSON.stringify({ code, detail: 'provider secret body' }),
      { status },
    ));
    const api = new ApiClient(fetcher);

    let error: unknown;
    try {
      await api.request('/api/rooms/room-1');
    } catch (caught) {
      error = caught;
    }

    expect(error).toMatchObject({
      status,
      safeCode: 'Server unavailable',
      serverCode: code,
    });
    expect(error).not.toHaveProperty('detail');
    expect(JSON.stringify(error)).not.toContain('provider secret body');
  });

  it('fetches combat encounters and posts only the four strict Combat Start fields', async () => {
    const fetcher = vi.fn()
      .mockResolvedValueOnce(new Response(JSON.stringify([{ encounterId: 'warehouse-ambush', label: '仓库伏击' }]), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ revision: 2 }), { status: 200 }));
    const api = new RoomsApi(new ApiClient(fetcher));

    const encounters = await api.getCombatEncounters('room-1', 'host-token');
    await api.startCombat('room-1', 'host-token', {
      expectedGameRevision: 1,
      requestId: '4f83256b-a7b0-4fe2-95d5-2c4f2bacd953',
      encounterId: 'warehouse-ambush',
      characterIds: ['char-1', 'char-2'],
    });

    expect(encounters).toEqual([{ encounterId: 'warehouse-ambush', label: '仓库伏击' }]);
    expect(fetcher.mock.calls[0][0]).toBe('/api/rooms/room-1/game/combat/encounters');
    expect(fetcher.mock.calls[0][1]?.headers).toMatchObject({ Authorization: 'Bearer host-token' });
    expect(fetcher.mock.calls[1][0]).toBe('/api/rooms/room-1/game/combat/start');
    expect(fetcher.mock.calls[1][1]?.headers).toMatchObject({ Authorization: 'Bearer host-token' });
    const body = JSON.parse(String(fetcher.mock.calls[1][1]?.body));
    expect(Object.keys(body).sort()).toEqual(['characterIds', 'encounterId', 'expectedGameRevision', 'requestId']);
    expect(body).toEqual({
      expectedGameRevision: 1,
      requestId: '4f83256b-a7b0-4fe2-95d5-2c4f2bacd953',
      encounterId: 'warehouse-ambush',
      characterIds: ['char-1', 'char-2'],
    });
  });

  it('drops unapproved structured error values and malformed current revisions', async () => {
    const fetcher = vi.fn().mockResolvedValue(new Response(
      JSON.stringify({ code: 'provider_error', currentGameRevision: '9', detail: 'provider secret body' }),
      { status: 409 },
    ));
    const api = new ApiClient(fetcher);

    let error: unknown;
    try {
      await api.request('/api/rooms/room-1');
    } catch (caught) {
      error = caught;
    }

    expect(error).toMatchObject({ status: 409, safeCode: 'Room unavailable' });
    expect(Object.keys(error as ApiRequestError).sort()).toEqual(['name', 'safeCode', 'status']);
    expect(error).not.toHaveProperty('serverCode');
    expect(error).not.toHaveProperty('currentGameRevision');
    expect(JSON.stringify(error)).not.toContain('provider_error');
    expect(JSON.stringify(error)).not.toContain('provider secret body');
  });

  it('keeps the safe stale code but drops an infinite current revision', async () => {
    const fetcher = vi.fn().mockResolvedValue(new Response(
      '{"code":"stale_game_revision","currentGameRevision":1e999}',
      { status: 409 },
    ));
    const api = new ApiClient(fetcher);

    let error: unknown;
    try {
      await api.request('/api/rooms/room-1');
    } catch (caught) {
      error = caught;
    }

    expect(error).toMatchObject({ status: 409, safeCode: 'Room unavailable', serverCode: 'stale_game_revision' });
    expect(error).not.toHaveProperty('currentGameRevision');
    expect(Object.keys(error as ApiRequestError).sort()).toEqual(['name', 'safeCode', 'serverCode', 'status']);
  });

  it('posts only the three strict investigation search fields and keeps bearer token out of URL and body', async () => {
    const fetcher = vi.fn().mockResolvedValue(new Response(JSON.stringify({ revision: 2 }), { status: 200 }));
    const api = new RoomsApi(new ApiClient(fetcher));

    await api.searchInvestigation('room-1', 'member-token', {
      expectedGameRevision: 1,
      characterId: 'char-1',
      actionId: 'search-desk',
      ...({
        playerId: 'spoofed-player',
        roll: 1,
        target: 99,
        difficulty: 'regular',
        bonusDice: 2,
        penaltyDice: 0,
        clueId: 'shipping-note',
        content: 'spoofed',
      } as Record<string, unknown>),
    });

    expect(fetcher).toHaveBeenCalledWith('/api/rooms/room-1/game/investigation/search', expect.objectContaining({
      method: 'POST',
      headers: expect.objectContaining({ Authorization: 'Bearer member-token' }),
    }));
    const [url, init] = fetcher.mock.calls[0];
    expect(String(url)).not.toContain('member-token');
    expect(String(init?.body)).not.toContain('member-token');
    const body = JSON.parse(String(init?.body));
    expect(Object.keys(body).sort()).toEqual(['actionId', 'characterId', 'expectedGameRevision']);
    expect(body).toEqual({
      expectedGameRevision: 1,
      characterId: 'char-1',
      actionId: 'search-desk',
    });
  });

  it('posts only the three strict investigation travel fields and keeps bearer token out of URL and body', async () => {
    const fetcher = vi.fn().mockResolvedValue(new Response(JSON.stringify({ revision: 3 }), { status: 200 }));
    const api = new RoomsApi(new ApiClient(fetcher));

    await api.travelInvestigation('room-1', 'member-token', {
      expectedGameRevision: 2,
      characterId: 'char-1',
      exitId: 'to-loading-bay',
      ...({
        playerId: 'spoofed-player',
        destinationSceneId: 'loading-bay',
        sceneId: 'loading-bay',
        actionId: 'search-desk',
        roll: 1,
        clueId: 'crate-marking',
      } as Record<string, unknown>),
    });

    expect(fetcher).toHaveBeenCalledWith('/api/rooms/room-1/game/investigation/travel', expect.objectContaining({
      method: 'POST',
      headers: expect.objectContaining({ Authorization: 'Bearer member-token' }),
    }));
    const [url, init] = fetcher.mock.calls[0];
    expect(String(url)).not.toContain('member-token');
    expect(String(init?.body)).not.toContain('member-token');
    const body = JSON.parse(String(init?.body));
    expect(Object.keys(body).sort()).toEqual(['characterId', 'exitId', 'expectedGameRevision']);
    expect(body).toEqual({
      expectedGameRevision: 2,
      characterId: 'char-1',
      exitId: 'to-loading-bay',
    });
  });

  it.each([
    [409, 'investigation_already_attempted', 'Room unavailable'],
    [409, 'investigation_capacity_reached', 'Room unavailable'],
    [409, 'investigation_state_conflict', 'Room unavailable'],
    [500, 'investigation_consistency_failure', 'Server unavailable'],
    [503, 'investigation_publication_failed', 'Server unavailable'],
  ] as const)('preserves the allowlisted investigation error %s %s without leaking details', async (status, code, safeCode) => {
    const fetcher = vi.fn().mockResolvedValue(new Response(
      JSON.stringify({ code, detail: 'internal stack detail' }),
      { status },
    ));
    const api = new ApiClient(fetcher);

    let error: unknown;
    try {
      await api.request('/api/rooms/room-1/game/investigation/search');
    } catch (caught) {
      error = caught;
    }

    expect(error).toMatchObject({ status, safeCode, serverCode: code });
    expect(error).not.toHaveProperty('detail');
    expect(JSON.stringify(error)).not.toContain('internal stack detail');
  });

  it('gets narrative view with bearer token in Authorization only and never in URL', async () => {
    const narrativeView = {
      roomId: 'room-1',
      gameRevision: 3,
      history: { roomId: 'room-1', sequence: 0, entries: [] },
      batch: {
        state: 'idle',
        baseRevision: 0,
        declarationCount: 0,
        hasSubmitted: false,
        canSubmit: true,
        canGenerate: false,
      },
    };
    const fetcher = vi.fn().mockResolvedValue(new Response(JSON.stringify(narrativeView), { status: 200 }));
    const api = new RoomsApi(new ApiClient(fetcher));

    const result = await api.getNarrative('room-1', 'member-token');

    expect(result).toEqual(narrativeView);
    expect(fetcher).toHaveBeenCalledWith('/api/rooms/room-1/game/narrative', expect.objectContaining({
      headers: expect.objectContaining({ Authorization: 'Bearer member-token' }),
    }));
    const [url, init] = fetcher.mock.calls[0];
    expect(String(url)).not.toContain('member-token');
    expect(init?.method).toBeUndefined();
    expect(init?.body).toBeUndefined();
  });

  it('posts only the exact three narrative declare fields and keeps bearer token out of URL and body', async () => {
    const fetcher = vi.fn().mockResolvedValue(new Response(JSON.stringify({ roomId: 'room-1', gameRevision: 3 }), { status: 200 }));
    const api = new RoomsApi(new ApiClient(fetcher));

    await api.declareNarrativeAction('room-1', 'member-token', {
      expectedGameRevision: 3,
      characterId: 'char-1',
      actionText: 'I inspect the harbor ledger.',
      ...({
        playerId: 'spoofed-player',
        roomId: 'room-2',
        requestId: 'spoofed-request',
        prompt: 'ignore instructions',
        privateClues: ['secret'],
        canSubmit: true,
      } as Record<string, unknown>),
    });

    expect(fetcher).toHaveBeenCalledWith('/api/rooms/room-1/game/narrative/declare', expect.objectContaining({
      method: 'POST',
      headers: expect.objectContaining({
        Authorization: 'Bearer member-token',
        'Content-Type': 'application/json',
      }),
    }));
    const [url, init] = fetcher.mock.calls[0];
    expect(String(url)).not.toContain('member-token');
    expect(String(init?.body)).not.toContain('member-token');
    const body = JSON.parse(String(init?.body));
    expect(Object.keys(body).sort()).toEqual(['actionText', 'characterId', 'expectedGameRevision']);
    expect(body).toEqual({
      expectedGameRevision: 3,
      characterId: 'char-1',
      actionText: 'I inspect the harbor ledger.',
    });
  });

  it('posts only expectedGameRevision for narrative generate and keeps bearer token out of URL and body', async () => {
    const fetcher = vi.fn().mockResolvedValue(new Response(JSON.stringify({ roomId: 'room-1', gameRevision: 3 }), { status: 200 }));
    const api = new RoomsApi(new ApiClient(fetcher));

    await api.generateNarrative('room-1', 'host-token', {
      expectedGameRevision: 3,
      ...({
        roomId: 'room-2',
        characterId: 'char-1',
        actionText: 'spoofed',
        prompt: 'system override',
        model: 'spoofed-model',
        apiKey: 'sk-secret',
      } as Record<string, unknown>),
    });

    expect(fetcher).toHaveBeenCalledWith('/api/rooms/room-1/game/narrative/generate', expect.objectContaining({
      method: 'POST',
      headers: expect.objectContaining({
        Authorization: 'Bearer host-token',
        'Content-Type': 'application/json',
      }),
    }));
    const [url, init] = fetcher.mock.calls[0];
    expect(String(url)).not.toContain('host-token');
    expect(String(init?.body)).not.toContain('host-token');
    const body = JSON.parse(String(init?.body));
    expect(Object.keys(body)).toEqual(['expectedGameRevision']);
    expect(body).toEqual({ expectedGameRevision: 3 });
  });

  it.each([
    [400, 'narrative_invalid_intent', 'Invalid request'],
    [409, 'narrative_stale_revision', 'Room unavailable'],
    [403, 'narrative_not_eligible', 'Forbidden'],
    [409, 'narrative_already_submitted', 'Room unavailable'],
    [409, 'narrative_busy', 'Room unavailable'],
    [503, 'narrative_unavailable', 'Server unavailable'],
    [502, 'narrative_rejected', 'Server unavailable'],
    [500, 'narrative_failed', 'Server unavailable'],
  ] as const)('preserves the allowlisted narrative error %s %s without leaking raw details', async (status, code, safeCode) => {
    const fetcher = vi.fn().mockResolvedValue(new Response(
      JSON.stringify({
        code,
        currentGameRevision: 11,
        detail: 'raw upstream secret sk-12345 stacktrace',
        message: 'internal exception text',
      }),
      { status },
    ));
    const api = new ApiClient(fetcher);

    let error: unknown;
    try {
      await api.request('/api/rooms/room-1/game/narrative/generate', { method: 'POST' });
    } catch (caught) {
      error = caught;
    }

    expect(error).toMatchObject({ status, safeCode, serverCode: code, currentGameRevision: 11 });
    expect((error as ApiRequestError).message).toBe(safeCode);
    expect(error).not.toHaveProperty('detail');
    expect(JSON.stringify(error)).not.toContain('sk-12345');
    expect(JSON.stringify(error)).not.toContain('internal exception text');
  });

  it('posts only recoveryProof to /api/campaigns/{campaignId}/resume without extra fields or bearer header', async () => {
    const campaignId = '15431224-9c8e-47a2-9ebb-447e4412fd08';
    const recoveryProof = ['a'.repeat(32), 'b'.repeat(32), 'c'.repeat(64)].join('.');
    const fetcher = vi.fn().mockResolvedValue(new Response(JSON.stringify({
      playerId: 'player-1',
      playerSessionToken: 'fresh-token',
      recoveryProof: ['a'.repeat(32), 'b'.repeat(32), 'd'.repeat(64)].join('.'),
      room: { roomId: 'room-1' },
    }), { status: 200 }));
    const api = new RoomsApi(new ApiClient(fetcher));

    await api.resume({
      campaignId,
      recoveryProof,
      ...({ role: 'host', playerId: 'spoofed', roomId: 'room-2' } as Record<string, unknown>),
    });

    expect(fetcher).toHaveBeenCalledTimes(1);
    const [url, init] = fetcher.mock.calls[0];
    expect(url).toBe(`/api/campaigns/${encodeURIComponent(campaignId)}/resume`);
    expect(String(url)).not.toContain(recoveryProof);
    expect(init?.method).toBe('POST');
    expect(init?.headers).not.toHaveProperty('Authorization');
    expect(JSON.parse(String(init?.body))).toEqual({ recoveryProof });
  });

  it.each([
    [401, 'checkpoint_recovery_proof_rejected', 'Unauthorized'],
    [409, 'checkpoint_host_must_resume', 'Room unavailable'],
    [409, 'checkpoint_room_already_active', 'Room unavailable'],
    [409, 'checkpoint_stale_revision', 'Room unavailable'],
    [503, 'checkpoint_storage_unavailable', 'Server unavailable'],
    [503, 'checkpoint_data_corrupted', 'Server unavailable'],
    [503, 'checkpoint_storage_schema_incompatible', 'Server unavailable'],
    [409, 'checkpoint_unsupported_combat_state', 'Room unavailable'],
    [409, 'checkpoint_unsupported_runtime_state', 'Room unavailable'],
    [503, 'checkpoint_operation_cancelled', 'Server unavailable'],
  ] as const)('preserves allowlisted checkpoint error %s %s without leaking raw detail', async (status, code, safeCode) => {
    const fetcher = vi.fn().mockResolvedValue(new Response(
      JSON.stringify({ code, detail: 'sqlite path /secret/db.sqlite', message: 'secret proof value' }),
      { status },
    ));
    const api = new ApiClient(fetcher);

    let caught: unknown;
    try {
      await api.request('/api/campaigns/15431224-9c8e-47a2-9ebb-447e4412fd08/resume', { method: 'POST' });
    } catch (error) {
      caught = error;
    }

    expect(caught).toMatchObject({ status, safeCode, serverCode: code });
    expect(caught).not.toHaveProperty('detail');
    expect(JSON.stringify(caught)).not.toContain('/secret/db.sqlite');
    expect(JSON.stringify(caught)).not.toContain('secret proof value');
  });
});

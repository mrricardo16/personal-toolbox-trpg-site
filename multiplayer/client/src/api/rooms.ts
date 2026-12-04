import type {
  DeclareNarrativeActionRequest,
  GenerateNarrativeRequest,
  NarrativeViewSnapshot,
} from '../contracts/narrative';
import type {
  AiConnectionTestResult,
  CombatEncounterPickerItem,
  CreateRoomRequest,
  GameCheckResult,
  GameSnapshot,
  InitializeGameRequest,
  JoinRoomRequest,
  PlayerCombatPassRequest,
  PlayerCombatRespondRequest,
  PlayerMeleeAttackRequest,
  RoomClosedResponse,
  RoomCreatedResponse,
  RoomJoinedResponse,
  RoomAiConfiguration,
  RoomSnapshot,
  ResolveCheckRequest,
  ResumeCampaignRequest,
  SearchInvestigationRequest,
  SetReadyRequest,
  StartCombatRequest,
  TravelInvestigationRequest,
  UpdateRoomAiConfigurationRequest,
} from '../contracts/rooms';
import { ApiClient } from './client';
import type { CheckpointStatus, CheckpointSummary } from '../contracts/checkpoint';
import type { RoomScenarioCatalogSnapshot, ScenarioAdapterClient, ScenarioAuthorImportPreview, ScenarioPublicSummary } from '../scenario/contracts';
import type { CharacterSheetDraftV1, CharacterSubmissionResult, Coc5RollTicketSnapshot, LuckRollTicketSnapshot, RoomCharacterSheetsSnapshot } from '../character/contracts';

export class RoomsApi {
  constructor(private readonly client = new ApiClient()) {}

  create(request: CreateRoomRequest): Promise<RoomCreatedResponse> {
    return this.client.request('/api/rooms', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(request),
    });
  }

  join(request: JoinRoomRequest): Promise<RoomJoinedResponse> {
    return this.client.request('/api/rooms/join', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(request),
    });
  }

  resume({ campaignId, recoveryProof }: ResumeCampaignRequest): Promise<RoomJoinedResponse> {
    return this.client.request(`/api/campaigns/${encodeURIComponent(campaignId)}/resume`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ recoveryProof }),
    });
  }

  getSnapshot(roomId: string, token: string): Promise<RoomSnapshot> {
    return this.client.request(`/api/rooms/${roomId}`, {
      headers: { Authorization: `Bearer ${token}` },
    });
  }

  ready(roomId: string, token: string, request: SetReadyRequest): Promise<RoomSnapshot> {
    return this.client.request(`/api/rooms/${roomId}/ready`, {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${token}`,
        'Content-Type': 'application/json',
      },
      body: JSON.stringify(request),
    });
  }

  leave(roomId: string, token: string): Promise<RoomSnapshot | RoomClosedResponse> {
    return this.client.request(`/api/rooms/${roomId}/leave`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${token}` },
    });
  }

  updateAiConfiguration(roomId: string, token: string, request: UpdateRoomAiConfigurationRequest): Promise<RoomAiConfiguration> {
    return this.client.request(`/api/rooms/${roomId}/ai-config`, {
      method: 'PUT',
      headers: {
        Authorization: `Bearer ${token}`,
        'Content-Type': 'application/json',
      },
      body: JSON.stringify(request),
    });
  }

  removeCredential(roomId: string, token: string): Promise<RoomAiConfiguration> {
    return this.client.request(`/api/rooms/${roomId}/credential`, {
      method: 'DELETE',
      headers: { Authorization: `Bearer ${token}` },
    });
  }

  testAiConnection(roomId: string, token: string): Promise<AiConnectionTestResult> {
    return this.client.request(`/api/rooms/${roomId}/ai-config/test`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${token}` },
    }, [409]);
  }

  getScenarioCatalog(roomId: string, token: string): Promise<RoomScenarioCatalogSnapshot> {
    return this.client.request(`/api/rooms/${roomId}/scenarios`, {
      headers: { Authorization: `Bearer ${token}` },
    });
  }

  scenarioAdapter(roomId: string, token: string): ScenarioAdapterClient {
    const post = <T>(command: 'preview' | 'import' | 'pin', body: string): Promise<T> =>
      this.client.request(`/api/rooms/${roomId}/scenarios/${command}`, {
        method: 'POST',
        headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
        body,
      });

    return {
      previewImport: (rawJson) => post<ScenarioAuthorImportPreview>('preview', rawJson),
      importScenario: (rawJson) => post<ScenarioAuthorImportPreview>('import', rawJson),
      selectScenario: ({ scenarioId, version, contentSha256 }) =>
        post<ScenarioPublicSummary>('pin', JSON.stringify({ scenarioId, version, contentSha256 })),
    };
  }

  getGame(roomId: string, token: string): Promise<GameSnapshot> {
    return this.client.request(`/api/rooms/${roomId}/game`, {
      headers: { Authorization: `Bearer ${token}` },
    });
  }

  getCheckpoint(roomId: string, token: string): Promise<CheckpointStatus> {
    return this.client.request(`/api/rooms/${roomId}/checkpoint`, {
      headers: { Authorization: `Bearer ${token}` },
    });
  }

  saveCheckpoint(roomId: string, token: string, expectedRevision: number): Promise<CheckpointSummary> {
    return this.client.request(`/api/rooms/${roomId}/checkpoint?expectedCheckpointRevision=${expectedRevision}`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${token}` },
    });
  }

  initializeGame(roomId: string, token: string, request: InitializeGameRequest): Promise<GameSnapshot> {
    return this.client.request(`/api/rooms/${roomId}/game/initialize`, {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${token}`,
        'Content-Type': 'application/json',
      },
      body: JSON.stringify(request),
    });
  }

  resolveCheck(roomId: string, token: string, request: ResolveCheckRequest): Promise<GameCheckResult> {
    return this.client.request(`/api/rooms/${roomId}/game/check`, {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${token}`,
        'Content-Type': 'application/json',
      },
      body: JSON.stringify(request),
    });
  }

  searchInvestigation(roomId: string, token: string, request: SearchInvestigationRequest): Promise<GameSnapshot> {
    const payload: SearchInvestigationRequest = {
      expectedGameRevision: request.expectedGameRevision,
      characterId: request.characterId,
      actionId: request.actionId,
    };
    return this.client.request(`/api/rooms/${roomId}/game/investigation/search`, {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${token}`,
        'Content-Type': 'application/json',
      },
      body: JSON.stringify(payload),
    });
  }

  travelInvestigation(roomId: string, token: string, request: TravelInvestigationRequest): Promise<GameSnapshot> {
    const payload: TravelInvestigationRequest = {
      expectedGameRevision: request.expectedGameRevision,
      characterId: request.characterId,
      exitId: request.exitId,
    };
    return this.client.request(`/api/rooms/${roomId}/game/investigation/travel`, {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${token}`,
        'Content-Type': 'application/json',
      },
      body: JSON.stringify(payload),
    });
  }

  meleeAttack(roomId: string, token: string, request: PlayerMeleeAttackRequest): Promise<GameSnapshot> {
    return this.client.request(`/api/rooms/${roomId}/game/combat/melee-attack`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
      body: JSON.stringify(request),
    });
  }

  respondToCombat(roomId: string, token: string, request: PlayerCombatRespondRequest): Promise<GameSnapshot> {
    return this.client.request(`/api/rooms/${roomId}/game/combat/respond`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
      body: JSON.stringify(request),
    });
  }

  passCombatTurn(roomId: string, token: string, request: PlayerCombatPassRequest): Promise<GameSnapshot> {
    return this.client.request(`/api/rooms/${roomId}/game/combat/pass`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
      body: JSON.stringify(request),
    });
  }

  getCombatEncounters(roomId: string, token: string): Promise<CombatEncounterPickerItem[]> {
    return this.client.request(`/api/rooms/${roomId}/game/combat/encounters`, {
      headers: { Authorization: `Bearer ${token}` },
    });
  }

  startCombat(roomId: string, token: string, request: StartCombatRequest): Promise<GameSnapshot> {
    return this.client.request(`/api/rooms/${roomId}/game/combat/start`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
      body: JSON.stringify(request),
    });
  }

  getCharacterSheets(roomId: string, token: string): Promise<RoomCharacterSheetsSnapshot> {
    return this.client.request(`/api/rooms/${roomId}/game/characters`, { headers: { Authorization: `Bearer ${token}` } });
  }

  rollCharacterCoc5(roomId: string, token: string): Promise<Coc5RollTicketSnapshot> {
    return this.client.request(`/api/rooms/${roomId}/game/characters/roll-coc5`, { method: 'POST', headers: { Authorization: `Bearer ${token}` } });
  }

  rollCharacterLuck(roomId: string, token: string): Promise<LuckRollTicketSnapshot> {
    return this.client.request(`/api/rooms/${roomId}/game/characters/roll-luck`, { method: 'POST', headers: { Authorization: `Bearer ${token}` } });
  }

  submitCharacterSheet(roomId: string, token: string, draft: CharacterSheetDraftV1): Promise<CharacterSubmissionResult> {
    return this.client.request(`/api/rooms/${roomId}/game/characters/submit`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
      body: JSON.stringify(draft),
    }, [400]);
  }

  initializeFromSheets(roomId: string, token: string): Promise<GameSnapshot> {
    return this.client.request(`/api/rooms/${roomId}/game/initialize-from-sheets`, { method: 'POST', headers: { Authorization: `Bearer ${token}` } });
  }

  getNarrative(roomId: string, token: string): Promise<NarrativeViewSnapshot> {
    return this.client.request(`/api/rooms/${roomId}/game/narrative`, {
      headers: { Authorization: `Bearer ${token}` },
    });
  }

  declareNarrativeAction(
    roomId: string,
    token: string,
    request: DeclareNarrativeActionRequest,
  ): Promise<NarrativeViewSnapshot> {
    const payload: DeclareNarrativeActionRequest = {
      expectedGameRevision: request.expectedGameRevision,
      characterId: request.characterId,
      actionText: request.actionText,
    };
    return this.client.request(`/api/rooms/${roomId}/game/narrative/declare`, {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${token}`,
        'Content-Type': 'application/json',
      },
      body: JSON.stringify(payload),
    });
  }

  generateNarrative(
    roomId: string,
    token: string,
    request: GenerateNarrativeRequest,
  ): Promise<NarrativeViewSnapshot> {
    const payload: GenerateNarrativeRequest = {
      expectedGameRevision: request.expectedGameRevision,
    };
    return this.client.request(`/api/rooms/${roomId}/game/narrative/generate`, {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${token}`,
        'Content-Type': 'application/json',
      },
      body: JSON.stringify(payload),
    });
  }
}

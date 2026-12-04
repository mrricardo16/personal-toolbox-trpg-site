import type { ScenarioViewerProjection } from '../scenario/contracts';

export interface PlayerSnapshot {
  playerId: string;
  nickname: string;
  isHost: boolean;
  isReady: boolean;
  isConnected: boolean;
}

export interface RoomAiConfiguration {
  provider: string;
  endpoint: string;
  model: string;
  credentialPresent: boolean;
}

export interface RoomSnapshot {
  roomId: string;
  inviteCode: string;
  hostPlayerId: string;
  maxPlayers: number;
  status: string;
  revision: number;
  players: PlayerSnapshot[];
  aiConfiguration: RoomAiConfiguration | null;
}

export interface CreateRoomRequest {
  nickname: string;
  maxPlayers: number;
}

export interface JoinRoomRequest {
  inviteCode: string;
  nickname: string;
}

export interface ResumeCampaignRequest {
  campaignId: string;
  recoveryProof: string;
}

export interface SetReadyRequest {
  isReady: boolean;
}

export interface RoomCreatedResponse {
  roomId: string;
  inviteCode: string;
  playerId: string;
  playerSessionToken: string;
  room: RoomSnapshot;
  recoveryProof?: string;
}

export interface RoomJoinedResponse {
  playerId: string;
  playerSessionToken: string;
  room: RoomSnapshot;
  recoveryProof?: string;
}

export interface RoomClosedResponse {
  roomWasClosed: boolean;
}

export interface UpdateRoomAiConfigurationRequest {
  provider: string;
  endpoint: string;
  model: string;
  apiKey?: string;
}

export interface AiConnectionTestResult {
  success: boolean;
  provider?: string | null;
  model?: string | null;
  latencyMs?: number | null;
  code?: string | null;
}

export interface CharacterSnapshot {
  characterId: string;
  ownerPlayerId: string;
  name: string;
  checkValues: Record<string, number>;
  health: CharacterHealthSnapshot | null;
}

export interface CharacterHealthSnapshot {
  currentHp: number;
  maxHp: number;
  majorWound: boolean;
  unconscious: boolean;
  dying: boolean;
  dead: boolean;
  stabilized: boolean;
}

export interface GameCheckRecord {
  checkId: string;
  playerId: string;
  characterId: string;
  checkKey: string;
  target: number;
  roll: number;
  successLevel: string;
  passed: boolean;
  gameRevision: number;
  createdAt: string;
}

export interface InvestigationActionSnapshot {
  actionId: string;
  label: string;
  characterId: string;
}

export interface InvestigationAttemptResultSnapshot {
  actionLabel?: string | null;
  actionId: string;
  checkId: string;
  characterId: string;
  checkKey: string;
  target: number;
  roll: number;
  successLevel: string;
  passed: boolean;
  gameRevision: number;
}

export interface InvestigationClueSnapshot {
  clueId: string;
  title: string;
  text: string;
  sourceCheckId: string;
}

export interface InvestigationExitSnapshot {
  exitId: string;
  label: string;
  characterId: string;
  destinationSceneId?: string | null;
}

export interface InvestigationSnapshot {
  sceneLabel?: string | null;
  sceneId: string;
  availableActions: InvestigationActionSnapshot[];
  lastAttempt: InvestigationAttemptResultSnapshot | null;
  discoveredClues: InvestigationClueSnapshot[];
  availableExits?: InvestigationExitSnapshot[];
}

export interface SearchInvestigationRequest {
  expectedGameRevision: number;
  characterId: string;
  actionId: string;
}

export interface TravelInvestigationRequest {
  expectedGameRevision: number;
  characterId: string;
  exitId: string;
}

export interface GameSnapshot {
  roomId: string;
  revision: number;
  status: string;
  createdAt: string;
  characters: CharacterSnapshot[];
  lastCheck?: GameCheckRecord | null;
  combat?: CombatSnapshot | null;
  investigation?: InvestigationSnapshot | null;
  scenario?: ScenarioViewerProjection | null;
}

export interface CombatParticipantStatsSnapshot {
  dex: number;
  fighting: number;
  dodge: number;
}

export interface CombatParticipantSnapshot {
  participantId: string;
  characterId: string | null;
  label: string;
  side: string;
  active: boolean;
  current: boolean;
  viewerOwned: boolean;
  stats: CombatParticipantStatsSnapshot | null;
}

export interface CombatExchangeSnapshot {
  outcome: string;
  winnerParticipantId: string | null;
  dispositionPending: boolean;
}

export interface CombatPendingSnapshot {
  role: string;
  status: string;
}

export interface CombatDamageSnapshot {
  exchangeId: string;
  ownerParticipantId: string;
  targetParticipantId: string;
  outcome: string;
  netDamage: number;
  targetDefeated: boolean;
}

export interface CombatPendingResponseSnapshot {
  exchangeId: string;
  availableResponses: Array<'dodge' | 'fight_back'>;
}

export interface CombatViewerActionsSnapshot {
  actorCharacterId: string | null;
  canMeleeAttack: boolean;
  canPass: boolean;
  eligibleTargetParticipantIds: string[];
  pendingResponse: CombatPendingResponseSnapshot | null;
}

export interface PlayerMeleeAttackRequest {
  expectedGameRevision: number;
  actorCharacterId: string;
  targetParticipantId: string;
}

export interface PlayerCombatRespondRequest {
  expectedGameRevision: number;
  exchangeId: string;
  response: 'dodge' | 'fight_back';
}

export interface PlayerCombatPassRequest {
  expectedGameRevision: number;
  actorCharacterId: string;
}

export type CombatEndReason =
  | 'investigators_defeated'
  | 'opposition_defeated'
  | 'combat_ended_before_resolution';

export interface CombatSnapshot {
  active: boolean;
  round: number;
  currentActorParticipantId: string | null;
  participants: CombatParticipantSnapshot[];
  lastExchange: CombatExchangeSnapshot | null;
  pending: CombatPendingSnapshot | null;
  lastDamage?: CombatDamageSnapshot | null;
  viewerActions?: CombatViewerActionsSnapshot | null;
  encounterId?: string | null;
  combatId?: string | null;
  endReason?: CombatEndReason | null;
}

export interface CombatEncounterPickerItem {
  encounterId: string;
  label: string;
}

export interface StartCombatRequest {
  expectedGameRevision: number;
  requestId: string;
  encounterId: string;
  characterIds: string[];
}

export interface CheckResolvedEvent {
  roomId: string;
  checkId: string;
  playerId: string;
  characterId: string;
  checkKey: string;
  gameRevision: number;
}

export interface InitializeGameRequest {
  characters: Array<{
    playerId: string;
    name: string;
    checkValues: Record<string, number>;
    health: {
      currentHp: number;
      maxHp: number;
      con: number;
    };
  }>;
}

export interface ResolveCheckRequest {
  characterId: string;
  checkKey: string;
}

export interface GameCheckResult {
  snapshot: GameSnapshot;
  check: {
    target: number;
    roll: number;
    successLevel: string;
    passed: boolean;
  };
}

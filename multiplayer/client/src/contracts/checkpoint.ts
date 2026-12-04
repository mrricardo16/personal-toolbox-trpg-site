export interface CheckpointSummary {
  campaignId: string;
  checkpointRevision: number;
  gameRevision: number;
}

export interface CheckpointStatus {
  enabled: boolean;
  checkpoint: CheckpointSummary | null;
}

const checkpointErrorCodes = [
  'checkpoint_invalid_request',
  'checkpoint_stale_revision',
  'checkpoint_recovery_proof_rejected',
  'checkpoint_room_already_active',
  'checkpoint_host_must_resume',
  'checkpoint_invalid_envelope',
  'checkpoint_invalid_payload',
  'checkpoint_unsupported_schema_version',
  'checkpoint_not_found',
  'checkpoint_data_corrupted',
  'checkpoint_already_exists',
  'checkpoint_unsupported_combat_state',
  'checkpoint_unsupported_runtime_state',
  'checkpoint_storage_schema_incompatible',
  'checkpoint_storage_unavailable',
  'checkpoint_payload_too_large',
  'checkpoint_operation_cancelled',
] as const;

export type CheckpointErrorCode = typeof checkpointErrorCodes[number];

export function isCheckpointErrorCode(value: unknown): value is CheckpointErrorCode {
  return checkpointErrorCodes.some(code => code === value);
}

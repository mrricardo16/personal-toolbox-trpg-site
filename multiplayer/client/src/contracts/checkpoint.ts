export interface CheckpointSummary {
  checkpointRevision: number;
  gameRevision: number;
}

export interface CheckpointStatus {
  enabled: boolean;
  checkpoint: CheckpointSummary | null;
}

const checkpointErrorCodes = [
  'checkpoint_stale_revision',
  'checkpoint_already_exists',
  'checkpoint_unsupported_combat_state',
  'checkpoint_unsupported_runtime_state',
  'checkpoint_storage_unavailable',
  'checkpoint_payload_too_large',
] as const;

export type CheckpointErrorCode = typeof checkpointErrorCodes[number];

export function isCheckpointErrorCode(value: unknown): value is CheckpointErrorCode {
  return checkpointErrorCodes.some(code => code === value);
}

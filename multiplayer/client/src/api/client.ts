import { isScenarioErrorCode, type ScenarioErrorCode } from '../scenario/contracts';
import { displayLabel } from '../i18n/zhCN';
import { isCheckpointErrorCode, type CheckpointErrorCode } from '../contracts/checkpoint';
export type FetchLike = typeof fetch;

export type StructuredServerCode =
  | 'stale_game_revision'
  | 'request_in_progress'
  | 'combat_consistency_failure'
  | 'investigation_already_attempted'
  | 'investigation_capacity_reached'
  | 'investigation_state_conflict'
  | 'investigation_consistency_failure'
  | 'investigation_publication_failed'
  | 'narrative_invalid_intent'
  | 'narrative_stale_revision'
  | 'narrative_not_eligible'
  | 'narrative_already_submitted'
  | 'narrative_busy'
  | 'narrative_unavailable'
  | 'narrative_rejected'
  | 'narrative_failed'
  | ScenarioErrorCode
  | CheckpointErrorCode;

function isStructuredServerCode(value: unknown): value is StructuredServerCode {
  return value === 'stale_game_revision'
    || value === 'request_in_progress'
    || value === 'combat_consistency_failure'
    || value === 'investigation_already_attempted'
    || value === 'investigation_capacity_reached'
    || value === 'investigation_state_conflict'
    || value === 'investigation_consistency_failure'
    || value === 'investigation_publication_failed'
    || value === 'narrative_invalid_intent'
    || value === 'narrative_stale_revision'
    || value === 'narrative_not_eligible'
    || value === 'narrative_already_submitted'
    || value === 'narrative_busy'
    || value === 'narrative_unavailable'
    || value === 'narrative_rejected'
    || value === 'narrative_failed'
    || isScenarioErrorCode(value)
    || isCheckpointErrorCode(value);
}

export class ApiRequestError extends Error {
  constructor(
    public readonly status: number,
    public readonly safeCode: string,
    serverCode?: string,
    currentGameRevision?: number,
  ) {
    super(safeCode);
    this.name = 'ApiRequestError';
    if (isStructuredServerCode(serverCode)) {
      this.serverCode = serverCode;
    }
    if (typeof currentGameRevision === 'number' && Number.isFinite(currentGameRevision)) {
      this.currentGameRevision = currentGameRevision;
    }
  }

  declare public readonly serverCode?: StructuredServerCode;
  declare public readonly currentGameRevision?: number;
}

async function readStructuredError(response: Response): Promise<Pick<ApiRequestError, 'serverCode' | 'currentGameRevision'>> {
  try {
    const body: unknown = await response.json();
    if (typeof body !== 'object' || body === null) return {};
    const record = body as Record<string, unknown>;
    return {
      ...(isStructuredServerCode(record.code) ? { serverCode: record.code } : {}),
      ...(typeof record.currentGameRevision === 'number' && Number.isFinite(record.currentGameRevision) ? { currentGameRevision: record.currentGameRevision } : {}),
    };
  } catch {
    return {};
  }
}

export function safeApiMessage(error: unknown): string {
  if (error instanceof ApiRequestError) {
    return displayLabel(error.safeCode);
  }

  if (error instanceof TypeError) {
    return '网络连接失败';
  }

  return '请求失败';
}

export function isTerminalSessionError(error: unknown): boolean {
  return error instanceof ApiRequestError && [401, 403, 404].includes(error.status);
}

function statusToSafeCode(status: number): string {
  switch (status) {
    case 400:
      return 'Invalid request';
    case 401:
      return 'Unauthorized';
    case 403:
      return 'Forbidden';
    case 404:
      return 'Room not found';
    case 409:
      return 'Room unavailable';
    default:
      return status >= 500 ? 'Server unavailable' : 'Request failed';
  }
}

export class ApiClient {
  constructor(private readonly fetcher: FetchLike = fetch.bind(globalThis)) {}

  async request<T>(path: string, init: RequestInit = {}, acceptedStatuses: readonly number[] = []): Promise<T> {
    let response: Response;
    try {
      response = await this.fetcher(path, {
        ...init,
        headers: {
          Accept: 'application/json',
          ...init.headers,
        },
      });
    } catch {
      throw new ApiRequestError(0, 'Network error');
    }

    if (!response.ok && !acceptedStatuses.includes(response.status)) {
      const structured = await readStructuredError(response);
      throw new ApiRequestError(response.status, statusToSafeCode(response.status), structured.serverCode, structured.currentGameRevision);
    }

    if (response.status === 204) {
      return undefined as T;
    }

    return await response.json() as T;
  }
}

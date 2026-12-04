import { ApiRequestError, safeApiMessage } from '../api/client';
import type { ResumeCampaignRequest } from '../contracts/rooms';

export type RecoveryRole = 'host' | 'player';

const UUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const EMPTY_UUID = '00000000-0000-0000-0000-000000000000';
const RECOVERY_PROOF_PATTERN = /^([0-9a-f]{32})\.([0-9a-f]{32})\.[0-9a-f]{64}$/;
const EMPTY_HEX_GUID = '00000000000000000000000000000000';

export interface ResumeValidationSuccess {
  ok: true;
  request: ResumeCampaignRequest;
}

export interface ResumeValidationFailure {
  ok: false;
  formError: string;
  campaignIdError: string;
  recoveryProofError: string;
}

export type ResumeValidationResult = ResumeValidationSuccess | ResumeValidationFailure;

export function validateCampaignId(raw: string): { valid: boolean; value: string; error: string } {
  const value = raw.trim();
  if (!value) {
    return { valid: false, value, error: '请输入战役编号（36 位 UUID 格式）。' };
  }

  if (!UUID_PATTERN.test(value) || value.toLowerCase() === EMPTY_UUID) {
    return { valid: false, value, error: '战役编号格式无效，请核对房主提供的 36 位 UUID（不能为全零）。' };
  }

  return { valid: true, value, error: '' };
}

export function validateRecoveryProof(raw: string): { valid: boolean; value: string; error: string } {
  const value = raw.trim();
  if (!value) {
    return { valid: false, value, error: '请输入你本人保存的个人恢复凭证。' };
  }

  const match = RECOVERY_PROOF_PATTERN.exec(value);
  if (!match || match[1] === EMPTY_HEX_GUID || match[2] === EMPTY_HEX_GUID) {
    return {
      valid: false,
      value,
      error: '个人恢复凭证格式无效，请完整粘贴三段式小写十六进制凭证（勿含多余字符）。',
    };
  }

  return { valid: true, value, error: '' };
}

export function validateResumeInput(campaignIdRaw: string, recoveryProofRaw: string): ResumeValidationResult {
  const campaign = validateCampaignId(campaignIdRaw);
  const proof = validateRecoveryProof(recoveryProofRaw);

  if (campaign.valid && proof.valid) {
    return {
      ok: true,
      request: {
        campaignId: campaign.value,
        recoveryProof: proof.value,
      },
    };
  }

  let formError: string;
  if (!campaign.valid && !proof.valid) {
    formError = '请输入有效的战役编号和个人恢复凭证。';
  } else if (!campaign.valid) {
    formError = campaign.error;
  } else {
    formError = proof.error;
  }

  return {
    ok: false,
    formError,
    campaignIdError: campaign.error,
    recoveryProofError: proof.error,
  };
}

export function formatResumeError(error: unknown): string {
  if (error instanceof ApiRequestError) {
    switch (error.serverCode) {
      case 'checkpoint_recovery_proof_rejected':
      case 'checkpoint_not_found':
        return '恢复凭证无效、已更换或与战役编号不匹配。请核对战役编号，并使用你本人最新保存的个人恢复凭证重试。';
      case 'checkpoint_host_must_resume':
        return '战役尚未重新开启，请先等待房主使用房主凭证恢复战役，再提交你的个人恢复凭证加入。';
      case 'checkpoint_room_already_active':
        return '该房间或你的成员会话已在运行中。若已在其他标签页打开，请返回原页面继续；否则请等待原会话关闭后再试。';
      case 'checkpoint_stale_revision':
        return '存档版本已变化（可能有成员刚恢复或房主刚保存存档），请确认凭证未失效后重新提交恢复。';
      case 'checkpoint_storage_unavailable':
        return '服务器存档存储当前不可用或未启用持久化，暂时无法恢复战役，请稍后重试或联系房主确认服务状态。';
      case 'checkpoint_data_corrupted':
        return '存档完整性校验失败，无法恢复此战役，请联系房主检查存档状态。';
      case 'checkpoint_storage_schema_incompatible':
      case 'checkpoint_unsupported_schema_version':
      case 'checkpoint_invalid_envelope':
      case 'checkpoint_invalid_payload':
        return '存档格式或版本与当前服务不兼容，无法恢复此战役。';
      case 'checkpoint_unsupported_combat_state':
      case 'checkpoint_unsupported_runtime_state':
        return '当前存档包含暂不支持恢复的战斗或运行状态，无法恢复。';
      case 'checkpoint_operation_cancelled':
        return '恢复请求已取消，请确认状态后重试。';
      case 'checkpoint_invalid_request':
        return '恢复请求参数无效，请核对战役编号和个人恢复凭证后重试。';
    }

    if (error.status === 0) {
      return '网络连接失败，未能确认恢复结果。请检查网络并确认凭证是否已更换后再试。';
    }
  }

  if (error instanceof TypeError) {
    return '网络连接失败，未能确认恢复结果。请检查网络并确认凭证是否已更换后再试。';
  }

  return safeApiMessage(error);
}

export function formatCheckpointSaveError(error: unknown): { message: string; invalidateStatus: boolean } {
  const code = error instanceof ApiRequestError ? error.serverCode : undefined;
  switch (code) {
    case 'checkpoint_stale_revision':
    case 'checkpoint_already_exists':
      return { message: '存档版本已变化，请刷新存档状态后再保存。', invalidateStatus: true };
    case 'checkpoint_unsupported_combat_state':
      return { message: '当前战斗状态暂不支持存档。', invalidateStatus: false };
    case 'checkpoint_unsupported_runtime_state':
      return { message: '当前游戏状态暂不支持存档。请先处理待完成的行动或叙事。', invalidateStatus: false };
    case 'checkpoint_payload_too_large':
      return { message: '当前战役数据超过存档上限。', invalidateStatus: false };
    case 'checkpoint_storage_unavailable':
      return { message: '服务器存档存储当前不可用，暂时无法保存战役，请稍后刷新状态重试。', invalidateStatus: true };
    case 'checkpoint_data_corrupted':
    case 'checkpoint_storage_schema_incompatible':
      return { message: '存档存储异常或格式不兼容，请联系管理员检查服务端存储。', invalidateStatus: true };
    default:
      return { message: '未能确认存档结果，请刷新存档状态。', invalidateStatus: true };
  }
}

export function formatCheckpointRefreshError(error: unknown): string {
  if (error instanceof ApiRequestError && error.serverCode === 'checkpoint_storage_unavailable') {
    return '服务器存档存储当前不可用，请稍后刷新重试。';
  }
  return '无法读取存档状态，请刷新后重试。';
}

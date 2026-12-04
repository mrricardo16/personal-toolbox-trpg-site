<script setup lang="ts">
import { onBeforeUnmount, ref } from 'vue';
import type { CreateRoomRequest, JoinRoomRequest, ResumeCampaignRequest } from '../contracts/rooms';
import { validateResumeInput, type RecoveryRole } from '../recovery/recovery';

const props = defineProps<{
  busy: boolean;
  errorMessage: string;
  statusMessage?: string;
}>();

const emit = defineEmits<{
  create: [request: CreateRoomRequest];
  join: [request: JoinRoomRequest];
  resume: [request: ResumeCampaignRequest];
}>();

const create昵称 = ref('');
const maxPlayers = ref(4);
const inviteCode = ref('');
const join昵称 = ref('');
const localError = ref('');
const recoveryRole = ref<RecoveryRole>('host');
const campaignId = ref('');
const recoveryProof = ref('');
const showProofInput = ref(false);
const campaignIdError = ref('');
const recoveryProofError = ref('');

function clearResumeFieldErrors(): void {
  campaignIdError.value = '';
  recoveryProofError.value = '';
}

function submitCreate(): void {
  if (props.busy) return;
  localError.value = '';
  clearResumeFieldErrors();
  if (!create昵称.value.trim() || maxPlayers.value < 1) {
    localError.value = '请输入昵称和有效的玩家人数上限。';
    return;
  }

  emit('create', { nickname: create昵称.value.trim(), maxPlayers: maxPlayers.value });
}

function submitJoin(): void {
  if (props.busy) return;
  localError.value = '';
  clearResumeFieldErrors();
  if (!inviteCode.value.trim() || !join昵称.value.trim()) {
    localError.value = '请输入邀请码和昵称。';
    return;
  }

  emit('join', { inviteCode: inviteCode.value.trim(), nickname: join昵称.value.trim() });
}

function submitResume(): void {
  if (props.busy) return;
  localError.value = '';
  clearResumeFieldErrors();

  const validation = validateResumeInput(campaignId.value, recoveryProof.value);
  if (!validation.ok) {
    localError.value = validation.formError;
    campaignIdError.value = validation.campaignIdError;
    recoveryProofError.value = validation.recoveryProofError;
    return;
  }

  campaignId.value = validation.request.campaignId;
  recoveryProof.value = '';
  showProofInput.value = false;
  emit('resume', validation.request);
}

function onCampaignIdInput(): void {
  if (campaignIdError.value) {
    campaignIdError.value = '';
  }
  if (localError.value) {
    localError.value = '';
  }
}

function onRecoveryProofInput(): void {
  if (recoveryProofError.value) {
    recoveryProofError.value = '';
  }
  if (localError.value) {
    localError.value = '';
  }
}

onBeforeUnmount(() => {
  recoveryProof.value = '';
  showProofInput.value = false;
});
</script>

<template>
  <main class="home-shell">
    <section class="hero-panel">
      <p class="eyebrow">TRPG / 多人大厅</p>
      <h1>召集调查员。<br /><span>共同推进故事。</span></h1>
      <p class="hero-copy">创建房间、通过邀请码加入，或在服务重启后凭战役编号与个人恢复凭证继续已存档的跑团。所有状态由服务端统一校验与同步。</p>
      <div class="principle-note"><span class="signal-dot" /> 服务端权威状态</div>
    </section>

    <section class="form-grid" aria-label="房间操作">
      <form class="card form-card" :aria-busy="busy ? 'true' : undefined" @submit.prevent="submitCreate">
        <div class="card-heading"><span class="step-mark">01</span><div><p class="card-kicker">创建跑团</p><h2>创建房间</h2></div></div>
        <label for="create-nickname">昵称</label>
        <input id="create-nickname" v-model="create昵称" :disabled="busy" autocomplete="nickname" placeholder="守秘人或玩家昵称" />
        <label for="max-players">人数上限</label>
        <input id="max-players" v-model.number="maxPlayers" :disabled="busy" type="number" min="1" max="12" />
        <button class="primary-button" :disabled="busy" type="submit">
          {{ busy ? '处理中…' : '创建房间' }} <span>↗</span>
        </button>
      </form>

      <form class="card form-card" :aria-busy="busy ? 'true' : undefined" @submit.prevent="submitJoin">
        <div class="card-heading"><span class="step-mark muted-mark">02</span><div><p class="card-kicker">加入跑团</p><h2>加入房间</h2></div></div>
        <label for="invite-code">邀请码</label>
        <input id="invite-code" v-model="inviteCode" :disabled="busy" autocomplete="off" placeholder="例如 NIGHT-42" />
        <label for="join-nickname">昵称</label>
        <input id="join-nickname" v-model="join昵称" :disabled="busy" autocomplete="nickname" placeholder="你的玩家昵称" />
        <button class="secondary-button" :disabled="busy" type="submit">
          {{ busy ? '处理中…' : '加入房间' }} <span>→</span>
        </button>
      </form>

      <form
        class="card form-card recovery-card"
        data-testid="resume-campaign-form"
        :aria-busy="busy ? 'true' : undefined"
        novalidate
        @submit.prevent="submitResume"
      >
        <div class="card-heading">
          <span class="step-mark muted-mark">03</span>
          <div>
            <p class="card-kicker">继续已存档战役</p>
            <h2>恢复战役</h2>
          </div>
        </div>

        <fieldset class="recovery-role-group" :disabled="busy">
          <legend>选择恢复指引身份（实际房主或成员身份仍由服务端依据凭证校验）</legend>
          <div class="recovery-role-options">
            <label class="recovery-role-option" :class="{ active: recoveryRole === 'host' }">
              <input
                v-model="recoveryRole"
                type="radio"
                name="recovery-role"
                value="host"
                data-testid="recovery-role-host"
              />
              <span>
                <strong>我是房主（先恢复战役）</strong>
                <small>服务重启后，须由房主先提交以重新开启房间</small>
              </span>
            </label>
            <label class="recovery-role-option" :class="{ active: recoveryRole === 'player' }">
              <input
                v-model="recoveryRole"
                type="radio"
                name="recovery-role"
                value="player"
                data-testid="recovery-role-player"
              />
              <span>
                <strong>我是原成员（房主恢复后加入）</strong>
                <small>等房主完成恢复后，使用自己的个人凭证重新加入</small>
              </span>
            </label>
          </div>
        </fieldset>

        <div class="recovery-role-guide" data-testid="recovery-role-guidance">
          <template v-if="recoveryRole === 'host'">
            <p><strong>房主恢复顺序：</strong>请填写此前在「战役存档」保存的<strong>战役编号</strong>，以及<strong>房主本人</strong>的个人恢复凭证。恢复成功后将建立新会话并更换你的凭证，随后即可通知原成员使用各自凭证重新加入。</p>
          </template>
          <template v-else>
            <p><strong>原成员恢复顺序：</strong>请先确认<strong>房主已完成恢复</strong>并向你提供<strong>战役编号</strong>，再输入<strong>你本人</strong>此前保存的个人恢复凭证。切勿输入或索取他人凭证；恢复成功后系统会为你更换新凭证。</p>
          </template>
        </div>

        <div class="recovery-fields">
          <div>
            <label for="campaign-id">
              战役编号
              <span class="label-note">可向本局原成员共享</span>
            </label>
            <input
              id="campaign-id"
              v-model="campaignId"
              :disabled="busy"
              :aria-invalid="campaignIdError ? 'true' : 'false'"
              :aria-describedby="campaignIdError ? 'campaign-id-hint campaign-id-error' : 'campaign-id-hint'"
              autocomplete="off"
              autocapitalize="off"
              spellcheck="false"
              maxlength="64"
              placeholder="例如 15431224-9c8e-47a2-9ebb-447e4412fd08"
              @input="onCampaignIdInput"
            />
            <p id="campaign-id-hint" class="field-hint">36 位 UUID 格式，由房主首次保存战役存档后提供。</p>
            <p v-if="campaignIdError" id="campaign-id-error" class="field-error" data-testid="campaign-id-error">
              {{ campaignIdError }}
            </p>
          </div>

          <div>
            <label for="recovery-proof">
              个人恢复凭证
              <span class="label-note">仅限本人私密使用，提交后立即清空</span>
            </label>
            <div class="input-with-action">
              <input
                id="recovery-proof"
                v-model="recoveryProof"
                :disabled="busy"
                :type="showProofInput ? 'text' : 'password'"
                :aria-invalid="recoveryProofError ? 'true' : 'false'"
                :aria-describedby="recoveryProofError ? 'recovery-proof-hint recovery-proof-error' : 'recovery-proof-hint'"
                autocomplete="off"
                autocapitalize="off"
                spellcheck="false"
                maxlength="160"
                placeholder="粘贴你本人保存的三段式个人恢复凭证"
                @input="onRecoveryProofInput"
              />
              <button
                class="inline-toggle-button"
                type="button"
                data-testid="recovery-proof-input-toggle"
                :disabled="busy"
                :aria-pressed="showProofInput ? 'true' : 'false'"
                @click="showProofInput = !showProofInput"
              >
                {{ showProofInput ? '隐藏输入' : '显示输入' }}
              </button>
            </div>
            <p id="recovery-proof-hint" class="field-hint">
              凭证为三段小写十六进制字符串，不会保存到浏览器存储中，每次恢复成功后旧凭证立即失效。
            </p>
            <p v-if="recoveryProofError" id="recovery-proof-error" class="field-error" data-testid="recovery-proof-error">
              {{ recoveryProofError }}
            </p>
          </div>
        </div>

        <button
          class="secondary-button"
          data-testid="resume-submit"
          :disabled="busy"
          :aria-busy="busy ? 'true' : undefined"
          type="submit"
        >
          <template v-if="busy">正在恢复战役…</template>
          <template v-else-if="recoveryRole === 'host'">以房主身份恢复战役</template>
          <template v-else>以原成员身份恢复加入</template>
          <span>→</span>
        </button>
      </form>
    </section>

    <p v-if="statusMessage && !localError && !errorMessage" class="status-banner" role="status" data-testid="home-status-banner">
      {{ statusMessage }}
    </p>
    <p v-if="localError || errorMessage" class="error-banner" role="alert" data-testid="home-error-banner">
      {{ localError || errorMessage }}
    </p>
  </main>
</template>

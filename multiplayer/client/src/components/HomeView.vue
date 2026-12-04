<script setup lang="ts">
import { ref } from 'vue';
import type { CreateRoomRequest, JoinRoomRequest, ResumeCampaignRequest } from '../contracts/rooms';

defineProps<{ busy: boolean; errorMessage: string }>();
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
const campaignId = ref('');
const recoveryProof = ref('');

function submitCreate(): void {
  localError.value = '';
  if (!create昵称.value.trim() || maxPlayers.value < 1) {
    localError.value = '请输入昵称和有效的玩家人数上限。';
    return;
  }

  emit('create', { nickname: create昵称.value.trim(), maxPlayers: maxPlayers.value });
}

function submitJoin(): void {
  localError.value = '';
  if (!inviteCode.value.trim() || !join昵称.value.trim()) {
    localError.value = '请输入邀请码和昵称。';
    return;
  }

  emit('join', { inviteCode: inviteCode.value.trim(), nickname: join昵称.value.trim() });
}
function submitResume(): void {
  localError.value = '';
  const id = campaignId.value.trim();
  const proof = recoveryProof.value.trim();
  if (!/^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(id)
    || !/^[0-9a-f]{32}\.[0-9a-f]{32}\.[0-9a-f]{64}$/.test(proof)) {
    localError.value = '请输入有效的战役编号和个人恢复凭证。';
    return;
  }

  recoveryProof.value = '';
  emit('resume', { campaignId: id, recoveryProof: proof });
}
</script>

<template>
  <main class="home-shell">
    <section class="hero-panel">
      <p class="eyebrow">TRPG / 多人大厅</p>
      <h1>召集调查员。<br /><span>共同推进故事。</span></h1>
      <p class="hero-copy">创建房间或通过邀请码加入跑团。所有房间状态由服务端统一同步。</p>
      <div class="principle-note"><span class="signal-dot" /> 服务端权威状态</div>
    </section>

    <section class="form-grid" aria-label="房间操作">
      <form class="card form-card" @submit.prevent="submitCreate">
        <div class="card-heading"><span class="step-mark">01</span><div><p class="card-kicker">创建跑团</p><h2>创建房间</h2></div></div>
        <label for="create-nickname">昵称</label>
        <input id="create-nickname" v-model="create昵称" autocomplete="nickname" placeholder="守秘人或玩家昵称" />
        <label for="max-players">人数上限</label>
        <input id="max-players" v-model.number="maxPlayers" type="number" min="1" max="12" />
        <button class="primary-button" :disabled="busy" type="submit">创建房间 <span>↗</span></button>
      </form>

      <form class="card form-card" @submit.prevent="submitJoin">
        <div class="card-heading"><span class="step-mark muted-mark">02</span><div><p class="card-kicker">加入跑团</p><h2>加入房间</h2></div></div>
        <label for="invite-code">邀请码</label>
        <input id="invite-code" v-model="inviteCode" autocomplete="off" placeholder="例如 NIGHT-42" />
        <label for="join-nickname">昵称</label>
        <input id="join-nickname" v-model="join昵称" autocomplete="nickname" placeholder="你的玩家昵称" />
        <button class="secondary-button" :disabled="busy" type="submit">加入房间 <span>→</span></button>
      </form>
      <form class="card form-card" @submit.prevent="submitResume">
        <h2>恢复战役</h2>
        <p class="muted-copy">由房主先恢复，其他原成员随后使用各自的凭证重新加入。</p>
        <label for="campaign-id">战役编号</label>
        <input id="campaign-id" v-model="campaignId" autocomplete="off" spellcheck="false" maxlength="36" />
        <label for="recovery-proof">个人恢复凭证</label>
        <input id="recovery-proof" v-model="recoveryProof" type="password" autocomplete="off" maxlength="130" />
        <button class="secondary-button" :disabled="busy" type="submit">恢复战役</button>
      </form>
    </section>

    <p v-if="localError || errorMessage" class="error-banner" role="alert">{{ localError || errorMessage }}</p>
  </main>
</template>

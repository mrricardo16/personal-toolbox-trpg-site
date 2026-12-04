<script setup lang="ts">
import { ref, watch } from 'vue';

const props = defineProps<{
  recoveryProof: string;
  isHost: boolean;
  resumed: boolean;
}>();

const emit = defineEmits<{
  clear: [];
}>();

const showProof = ref(false);
const copyStatus = ref('');
const copyError = ref('');

watch(() => props.recoveryProof, () => {
  showProof.value = false;
  copyStatus.value = '';
  copyError.value = '';
});

function toggleProofVisibility(): void {
  showProof.value = !showProof.value;
}

async function copyProof(): Promise<void> {
  copyStatus.value = '';
  copyError.value = '';
  try {
    if (!navigator.clipboard || typeof navigator.clipboard.writeText !== 'function') {
      throw new Error('Clipboard unavailable');
    }
    await navigator.clipboard.writeText(props.recoveryProof);
    copyStatus.value = '个人恢复凭证已复制到剪贴板，请妥善保存。';
  } catch {
    copyError.value = '当前浏览器不支持自动复制，请点击“显示凭证”后手动复制保存。';
  }
}
</script>

<template>
  <section class="card game-card recovery-proof-card" data-testid="recovery-proof-card" aria-labelledby="recovery-proof-heading">
    <div class="section-heading">
      <div>
        <p class="card-kicker">{{ isHost ? '房主私密恢复凭证' : '原成员私密恢复凭证' }}</p>
        <h2 id="recovery-proof-heading">个人恢复凭证</h2>
      </div>
      <span v-if="resumed" class="recovery-proof-badge" data-testid="recovery-proof-rotated-badge">
        已更换新凭证
      </span>
    </div>

    <p v-if="resumed" class="success-banner" role="status" data-testid="recovery-proof-rotated-notice">
      旧恢复凭证已失效。本次恢复已为你签发新的个人恢复凭证，请立即替换旧记录并妥善保存。
    </p>

    <p class="muted-copy recovery-proof-copy">
      <template v-if="isHost">
        此凭证仅限房主本人保存与使用，切勿分享给其他玩家。保存战役存档后，请将「战役存档」中的战役编号告知原成员；服务重启后须由房主先恢复战役。
      </template>
      <template v-else>
        此凭证仅限你本人保存与使用，切勿分享给房主或其他玩家。服务重启后，请等待房主先恢复战役并向你提供战役编号，再使用此凭证重新加入。
      </template>
    </p>

    <p class="field-hint">
      安全提示：凭证仅暂存于当前页面内存中，不会写入浏览器本地存储，刷新或离开页面后将不再显示。
    </p>

    <div class="recovery-proof-actions">
      <button
        class="secondary-button"
        type="button"
        data-testid="recovery-proof-toggle"
        :aria-expanded="showProof ? 'true' : 'false'"
        aria-controls="personal-recovery-proof-value"
        @click="toggleProofVisibility"
      >
        {{ showProof ? '隐藏凭证' : '显示凭证' }}
      </button>
      <button
        class="secondary-button"
        type="button"
        data-testid="recovery-proof-copy"
        @click="copyProof"
      >
        复制凭证
      </button>
      <button
        class="quiet-button"
        type="button"
        data-testid="recovery-proof-clear"
        @click="emit('clear')"
      >
        我已保存，清除本页显示
      </button>
    </div>

    <div v-if="showProof" class="recovery-proof-value-box">
      <input
        id="personal-recovery-proof-value"
        :value="recoveryProof"
        readonly
        aria-label="个人恢复凭证"
        autocomplete="off"
        spellcheck="false"
        data-testid="recovery-proof-value"
      />
    </div>

    <p v-if="copyStatus" class="success-banner" role="status" data-testid="recovery-proof-copy-status">{{ copyStatus }}</p>
    <p v-if="copyError" class="error-banner" role="alert" data-testid="recovery-proof-copy-error">{{ copyError }}</p>
  </section>
</template>

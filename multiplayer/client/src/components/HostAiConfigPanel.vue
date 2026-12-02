<script setup lang="ts">
import { ref, watch } from 'vue';
import type { AiConnectionTestResult, RoomAiConfiguration, RoomSnapshot } from '../contracts/rooms';
import { safeApiMessage } from '../api/client';
import { RoomsApi } from '../api/rooms';

const defaultProvider = 'deepseek';
const defaultEndpoint = 'https://api.deepseek.com/v1/chat/completions';

const props = defineProps<{
  api: RoomsApi;
  roomId: string;
  token: string;
  configuration?: RoomAiConfiguration | null;
}>();

const emit = defineEmits<{ snapshot: [snapshot: RoomSnapshot] }>();
const provider = ref(defaultProvider);
const endpoint = ref(defaultEndpoint);
const model = ref('deepseek-chat');
const apiKey = ref('');
const busy = ref(false);
const testBusy = ref(false);
const errorMessage = ref('');
const resultMessage = ref('');

watch(() => props.configuration, (configuration) => {
  if (!configuration) return;
  provider.value = configuration.provider;
  endpoint.value = configuration.endpoint;
  model.value = configuration.model;
}, { immediate: true });

function applyProviderPreset(): void {
  if (provider.value === defaultProvider && !endpoint.value) {
    endpoint.value = defaultEndpoint;
  }
}

function connectionResultMessage(result: AiConnectionTestResult): string {
  if (result.success) {
    return result.latencyMs == null ? '模型服务连接成功。' : `连接成功 · ${result.latencyMs} ms`;
  }

  switch (result.code) {
    case 'TEST_BUSY': return '连接测试正在进行。';
    case 'ENDPOINT_REJECTED': return '接口地址不符合服务端安全策略。';
    case 'CREDENTIAL_MISSING': return '请先保存 API 密钥再测试连接。';
    case 'PROVIDER_UNAUTHORIZED': return '模型服务拒绝了该密钥。';
    case 'TIMEOUT': return '模型服务连接超时。';
    default: return result.code ? `连接测试失败：${result.code}` : '连接测试失败。';
  }
}

async function saveConfiguration(): Promise<void> {
  errorMessage.value = '';
  resultMessage.value = '';
  if (!provider.value.trim() || !endpoint.value.trim() || !model.value.trim()) {
    errorMessage.value = '请填写服务商、接口地址和模型。';
    return;
  }

  let submitted = false;
  busy.value = true;
  try {
    await props.api.updateAiConfiguration(props.roomId, props.token, {
      provider: provider.value.trim(),
      endpoint: endpoint.value.trim(),
      model: model.value.trim(),
      ...(apiKey.value ? { apiKey: apiKey.value } : {}),
    });
    submitted = true;
    emit('snapshot', await props.api.getSnapshot(props.roomId, props.token));
    resultMessage.value = 'AI 配置已保存。';
  } catch (error) {
    errorMessage.value = safeApiMessage(error);
    submitted = true;
  } finally {
    if (submitted) apiKey.value = '';
    busy.value = false;
  }
}

async function removeCredential(): Promise<void> {
  if (!window.confirm('Remove the room API key?')) return;
  errorMessage.value = '';
  resultMessage.value = '';
  busy.value = true;
  try {
    await props.api.removeCredential(props.roomId, props.token);
    emit('snapshot', await props.api.getSnapshot(props.roomId, props.token));
    resultMessage.value = 'API 密钥已移除。';
  } catch (error) {
    errorMessage.value = safeApiMessage(error);
  } finally {
    apiKey.value = '';
    busy.value = false;
  }
}

async function testConnection(): Promise<void> {
  errorMessage.value = '';
  resultMessage.value = '';
  testBusy.value = true;
  try {
    resultMessage.value = connectionResultMessage(await props.api.testAiConnection(props.roomId, props.token));
  } catch (error) {
    errorMessage.value = safeApiMessage(error);
  } finally {
    testBusy.value = false;
  }
}
</script>

<template>
  <section class="card ai-card">
    <div class="section-heading"><div><p class="card-kicker">房主设置</p><h2>AI 模型配置</h2></div><span class="credential-state">密钥配置： <strong>{{ configuration?.credentialPresent ? '已配置' : '未配置' }}</strong></span></div>
    <div class="ai-form-grid">
      <div><label for="ai-provider">服务商</label><select id="ai-provider" v-model="provider" @change="applyProviderPreset"><option value="deepseek">DeepSeek</option><option value="openai-compatible">兼容 OpenAI</option></select></div>
      <div><label for="ai-model">模型</label><input id="ai-model" v-model="model" autocomplete="off" /></div>
    </div>
    <label for="ai-endpoint">接口地址</label>
    <input id="ai-endpoint" v-model="endpoint" autocomplete="url" spellcheck="false" />
    <label for="ai-key">API 密钥 <span class="label-note">不会保存在浏览器中</span></label>
    <input id="ai-key" v-model="apiKey" type="password" autocomplete="new-password" spellcheck="false" placeholder="输入新密钥或替换现有密钥" />
    <div class="ai-actions">
      <button class="primary-button" :disabled="busy" type="button" @click="saveConfiguration">保存配置 <span>↗</span></button>
      <button class="secondary-button" :disabled="testBusy" type="button" @click="testConnection">测试连接 <span>→</span></button>
      <button class="quiet-button" :disabled="busy" type="button" @click="removeCredential">移除 API 密钥</button>
    </div>
    <p v-if="resultMessage" class="success-banner" role="status">{{ resultMessage }}</p>
    <p v-if="errorMessage" class="error-banner" role="alert">{{ errorMessage }}</p>
  </section>
</template>

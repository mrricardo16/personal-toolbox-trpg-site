import { flushPromises, mount } from '@vue/test-utils';
import { describe, expect, it, vi } from 'vitest';
import { ApiClient } from '../api/client';
import { RoomsApi } from '../api/rooms';
import HostCheckpointPanel from './HostCheckpointPanel.vue';

const setup = (...responses: unknown[]) => {
  const fetcher = vi.fn<typeof fetch>();
  for (const response of responses) {
    fetcher.mockResolvedValueOnce(Response.json(response));
  }
  const api = new RoomsApi(new ApiClient(fetcher));
  const wrapper = mount(HostCheckpointPanel, { props: { api, roomId: 'room-1', token: 'session-test-only' } });
  return { fetcher, wrapper };
};

describe('HostCheckpointPanel', () => {
  it('reads the server revision, explicitly saves without a payload, and shows the receipt', async () => {
    const { fetcher, wrapper } = setup(
      { enabled: true, checkpoint: { checkpointRevision: 3, gameRevision: 10 } },
      { checkpointRevision: 4, gameRevision: 11 },
    );
    await flushPromises();
    expect(fetcher).toHaveBeenCalledTimes(1);
    expect(wrapper.text()).toContain('第 3 版');
    await wrapper.get('[data-testid="checkpoint-save"]').trigger('click');
    await flushPromises();
    expect(fetcher).toHaveBeenNthCalledWith(2, '/api/rooms/room-1/checkpoint?expectedCheckpointRevision=3', {
      method: 'POST',
      headers: { Accept: 'application/json', Authorization: 'Bearer session-test-only' },
    });
    expect(wrapper.get('[role="status"]').text()).toBe('已保存当前战役。');
    expect(wrapper.text()).toContain('第 4 版');
    expect(wrapper.html()).not.toContain('session-test-only');
  });

  it('requires an explicit refresh after a stale save and does not replay it', async () => {
    const { fetcher, wrapper } = setup({ enabled: true, checkpoint: null });
    fetcher.mockResolvedValueOnce(Response.json(
      { code: 'checkpoint_stale_revision', currentCheckpointRevision: 1 }, { status: 409 },
    ));
    fetcher.mockResolvedValueOnce(Response.json({ enabled: true, checkpoint: { checkpointRevision: 1, gameRevision: 2 } }));
    await flushPromises();
    await wrapper.get('[data-testid="checkpoint-save"]').trigger('click');
    await flushPromises();
    expect(wrapper.get('[role="alert"]').text()).toContain('存档版本已变化');
    expect(wrapper.find('[data-testid="checkpoint-save"]').exists()).toBe(false);
    expect(fetcher).toHaveBeenCalledTimes(2);
    await wrapper.get('[data-testid="checkpoint-refresh"]').trigger('click');
    await flushPromises();
    expect(fetcher).toHaveBeenCalledTimes(3);
    expect(wrapper.text()).toContain('第 1 版');
  });

  it('maps unsupported combat to safe Chinese copy and preserves the previous receipt', async () => {
    const { fetcher, wrapper } = setup({ enabled: true, checkpoint: { checkpointRevision: 2, gameRevision: 8 } });
    fetcher.mockResolvedValueOnce(Response.json(
      { code: 'checkpoint_unsupported_combat_state', detail: 'private error' }, { status: 409 },
    ));
    await flushPromises();
    await wrapper.get('[data-testid="checkpoint-save"]').trigger('click');
    await flushPromises();
    expect(wrapper.get('[role="alert"]').text()).toBe('当前战斗状态暂不支持存档。');
    expect(wrapper.text()).toContain('最近存档：第 2 版');
    expect(wrapper.text()).not.toContain('private error');
  });

  it('does not offer a save if the server has not enabled persistence', async () => {
    const { fetcher, wrapper } = setup({ enabled: false, checkpoint: null });
    await flushPromises();
    expect(wrapper.text()).toContain('服务器尚未启用战役存档。');
    expect(wrapper.find('[data-testid="checkpoint-save"]').exists()).toBe(false);
    expect(fetcher).toHaveBeenCalledTimes(1);
  });

  it('copies the shared campaign id and handles clipboard failure safely', async () => {
    const campaignId = '15431224-9c8e-47a2-9ebb-447e4412fd08';
    const { wrapper } = setup({
      enabled: true,
      checkpoint: { campaignId, checkpointRevision: 2, gameRevision: 5 },
    });
    await flushPromises();

    const writeText = vi.fn().mockResolvedValueOnce(undefined).mockRejectedValueOnce(new Error('denied'));
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText },
    });

    expect(wrapper.get('[data-testid="checkpoint-campaign-id"]').text()).toBe(campaignId);
    await wrapper.get('[data-testid="checkpoint-copy-campaign-id"]').trigger('click');
    await flushPromises();
    expect(writeText).toHaveBeenCalledWith(campaignId);
    expect(wrapper.get('[role="status"]').text()).toContain('已复制战役编号');

    await wrapper.get('[data-testid="checkpoint-copy-campaign-id"]').trigger('click');
    await flushPromises();
    expect(wrapper.get('[role="alert"]').text()).toContain('手动复制');
  });

  it('maps unavailable checkpoint storage to specific actionable Chinese errors on save and refresh', async () => {
    const { fetcher, wrapper } = setup({
      enabled: true,
      checkpoint: { campaignId: '15431224-9c8e-47a2-9ebb-447e4412fd08', checkpointRevision: 1, gameRevision: 4 },
    });
    fetcher.mockResolvedValueOnce(Response.json(
      { code: 'checkpoint_storage_unavailable', detail: 'disk io error' },
      { status: 503 },
    ));
    fetcher.mockResolvedValueOnce(Response.json(
      { code: 'checkpoint_storage_unavailable', detail: 'disk io error' },
      { status: 503 },
    ));
    await flushPromises();

    await wrapper.get('[data-testid="checkpoint-save"]').trigger('click');
    await flushPromises();
    expect(wrapper.get('[role="alert"]').text()).toContain('服务器存档存储当前不可用');
    expect(wrapper.text()).not.toContain('disk io error');
    expect(wrapper.find('[data-testid="checkpoint-save"]').exists()).toBe(false);

    await wrapper.get('[data-testid="checkpoint-refresh"]').trigger('click');
    await flushPromises();
    expect(wrapper.get('[role="alert"]').text()).toContain('服务器存档存储当前不可用');
  });
});

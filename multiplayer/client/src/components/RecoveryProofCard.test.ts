import { beforeEach, describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import RecoveryProofCard from './RecoveryProofCard.vue';

const PROOF_A = ['a'.repeat(32), 'b'.repeat(32), 'c'.repeat(64)].join('.');
const PROOF_B = ['a'.repeat(32), 'b'.repeat(32), 'd'.repeat(64)].join('.');

describe('RecoveryProofCard', () => {
  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
  });

  it('keeps the proof hidden by default, distinguishes host guidance, and hides again when rotated', async () => {
    const wrapper = mount(RecoveryProofCard, {
      props: {
        recoveryProof: PROOF_A,
        isHost: true,
        resumed: false,
      },
    });

    expect(wrapper.text()).toContain('房主私密恢复凭证');
    expect(wrapper.find('[data-testid="recovery-proof-rotated-notice"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="recovery-proof-value"]').exists()).toBe(false);
    expect(wrapper.html()).not.toContain(PROOF_A);
    expect(wrapper.get('[data-testid="recovery-proof-toggle"]').attributes('aria-expanded')).toBe('false');

    await wrapper.get('[data-testid="recovery-proof-toggle"]').trigger('click');
    expect(wrapper.get('[data-testid="recovery-proof-toggle"]').attributes('aria-expanded')).toBe('true');
    expect(wrapper.get<HTMLInputElement>('[data-testid="recovery-proof-value"]').element.value).toBe(PROOF_A);

    await wrapper.setProps({ recoveryProof: PROOF_B, resumed: true });
    expect(wrapper.find('[data-testid="recovery-proof-rotated-notice"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="recovery-proof-value"]').exists()).toBe(false);
    expect(wrapper.html()).not.toContain(PROOF_A);
    expect(wrapper.html()).not.toContain(PROOF_B);
  });

  it('shows player-specific privacy guidance, supports clipboard copy with fallback, and emits clear', async () => {
    const writeText = vi.fn().mockResolvedValueOnce(undefined).mockRejectedValueOnce(new Error('blocked'));
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText },
    });

    const wrapper = mount(RecoveryProofCard, {
      props: {
        recoveryProof: PROOF_A,
        isHost: false,
        resumed: true,
      },
    });

    expect(wrapper.text()).toContain('原成员私密恢复凭证');
    expect(wrapper.text()).toContain('切勿分享给房主或其他玩家');
    expect(wrapper.get('[data-testid="recovery-proof-rotated-notice"]').text()).toContain('旧恢复凭证已失效');

    await wrapper.get('[data-testid="recovery-proof-copy"]').trigger('click');
    await flushPromises();
    expect(writeText).toHaveBeenCalledWith(PROOF_A);
    expect(wrapper.get('[data-testid="recovery-proof-copy-status"]').text()).toContain('已复制到剪贴板');
    expect(sessionStorage.length).toBe(0);
    expect(localStorage.length).toBe(0);

    await wrapper.get('[data-testid="recovery-proof-copy"]').trigger('click');
    await flushPromises();
    expect(wrapper.get('[data-testid="recovery-proof-copy-error"]').text()).toContain('手动复制');

    await wrapper.get('[data-testid="recovery-proof-clear"]').trigger('click');
    expect(wrapper.emitted('clear')).toHaveLength(1);
  });
});

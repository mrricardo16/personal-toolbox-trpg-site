import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it, vi } from 'vitest';
import { mount } from '@vue/test-utils';
import type { AiNarrativeSafeStatus, AiNarrativeSnapshot } from '../contracts/narrative';
import AiNarrativePanel from './AiNarrativePanel.vue';

describe('AiNarrativePanel', () => {
  it('renders an accessible empty state when snapshot is null or empty', () => {
    const nullWrapper = mount(AiNarrativePanel, {
      props: { snapshot: null },
    });

    const section = nullWrapper.get('[data-testid="ai-narrative-panel"]');
    const heading = nullWrapper.get('h2');
    expect(section.attributes('aria-labelledby')).toBe(heading.attributes('id'));
    expect(section.attributes('aria-busy')).toBe('false');
    expect(nullWrapper.get('[data-testid="ai-narrative-empty"]').text()).toContain('尚无公开叙事。');
    expect(nullWrapper.find('[data-testid="ai-narrative-list"]').exists()).toBe(false);
    expect(nullWrapper.find('[data-testid="ai-narrative-pending"]').exists()).toBe(false);

    const emptyWrapper = mount(AiNarrativePanel, {
      props: {
        snapshot: {
          roomId: 'room-1',
          sequence: 0,
          entries: [],
        },
      },
    });

    expect(emptyWrapper.get('[data-testid="ai-narrative-sequence"]').text()).toContain('序号 0');
    expect(emptyWrapper.get('[data-testid="ai-narrative-empty"]').text()).toContain('尚无公开叙事。');
  });

  it('renders pending indication when busy or status is pending and maps safe statuses without echoing raw errors', () => {
    const busyWrapper = mount(AiNarrativePanel, {
      props: { snapshot: null, busy: true },
    });

    expect(busyWrapper.get('[data-testid="ai-narrative-panel"]').attributes('aria-busy')).toBe('true');
    expect(busyWrapper.get('[data-testid="ai-narrative-pending"]').text()).toContain('守秘人正在生成叙事');
    expect(busyWrapper.find('[data-testid="ai-narrative-status"]').exists()).toBe(false);

    const rawProviderLeak = 'HTTP 502 upstream OpenAI key sk-secret-12345 stacktrace';
    const unsafeStatusWrapper = mount(AiNarrativePanel, {
      props: {
        snapshot: null,
        status: rawProviderLeak as unknown as AiNarrativeSafeStatus,
      },
    });

    expect(unsafeStatusWrapper.get('[data-testid="ai-narrative-status"]').text()).toBe(
      '叙事暂不可用。',
    );
    expect(unsafeStatusWrapper.text()).not.toContain(rawProviderLeak);
    expect(unsafeStatusWrapper.html()).not.toContain('sk-secret-12345');

    const pendingStatusWrapper = mount(AiNarrativePanel, {
      props: { snapshot: null, status: 'pending' },
    });
    expect(pendingStatusWrapper.get('[data-testid="ai-narrative-panel"]').attributes('aria-busy')).toBe('true');
    expect(pendingStatusWrapper.get('[data-testid="ai-narrative-pending"]').text()).toContain('守秘人正在生成叙事');
    expect(pendingStatusWrapper.find('[data-testid="ai-narrative-status"]').exists()).toBe(false);

    const idleWrapper = mount(AiNarrativePanel, {
      props: { snapshot: null, status: 'idle' },
    });
    expect(idleWrapper.find('[data-testid="ai-narrative-status"]').exists()).toBe(false);

    const staleWrapper = mount(AiNarrativePanel, {
      props: { snapshot: null, status: 'stale' },
    });
    expect(staleWrapper.get('[data-testid="ai-narrative-status"]').attributes('role')).toBe('status');
    expect(staleWrapper.get('[data-testid="ai-narrative-status"]').text()).toBe(
      '房间状态已变化，本次叙事已取消。',
    );

    const failedWrapper = mount(AiNarrativePanel, {
      props: { snapshot: null, status: 'failed' },
    });
    expect(failedWrapper.get('[data-testid="ai-narrative-status"]').attributes('role')).toBe('alert');
    expect(failedWrapper.get('[data-testid="ai-narrative-status"]').text()).toBe(
      '叙事未能完成，请稍后重试。',
    );
  });

  it('renders multiple entries in chronological sequence, preserves line breaks, escapes HTML, and never renders request UUIDs', () => {
    const uuid1 = '550e8400-e29b-41d4-a716-446655440001';
    const uuid2 = '550e8400-e29b-41d4-a716-446655440002';
    const xssPayload = '<script>window.__xss=true</script><img src="x" onerror="alert(1)" />\nLine two & <b>bold</b>';

    const snapshot: AiNarrativeSnapshot = {
      roomId: 'room-1',
      sequence: 2,
      entries: [
        {
          sequence: 2,
          requestId: uuid2,
          baseRevision: 8,
          narrative: xssPayload,
        },
        {
          sequence: 1,
          requestId: uuid1,
          baseRevision: 7,
          narrative: 'First line.\nSecond line in the harbor fog.',
        },
      ],
    };

    const originalOrder = snapshot.entries.map((entry) => entry.sequence);

    const wrapper = mount(AiNarrativePanel, {
      props: { snapshot },
    });

    // Does not mutate caller-supplied snapshot array.
    expect(snapshot.entries.map((entry) => entry.sequence)).toEqual(originalOrder);

    const renderedItems = wrapper.findAll('[data-testid="ai-narrative-list"] > li');
    expect(renderedItems).toHaveLength(2);
    expect(renderedItems[0].attributes('data-testid')).toBe('ai-narrative-entry-1');
    expect(renderedItems[1].attributes('data-testid')).toBe('ai-narrative-entry-2');

    const texts = wrapper.findAll('[data-testid="ai-narrative-entry-text"]');
    expect(texts[0].text()).toBe('First line.\nSecond line in the harbor fog.');
    expect(texts[1].text()).toBe(xssPayload);
    expect((texts[0].element as HTMLElement).style.whiteSpace).toBe('pre-wrap');
    expect((texts[1].element as HTMLElement).style.whiteSpace).toBe('pre-wrap');

    // Script-like / HTML-like content is escaped as plain text and never interpreted as DOM elements.
    expect(wrapper.findAll('script')).toHaveLength(0);
    expect(wrapper.findAll('img')).toHaveLength(0);
    expect(wrapper.findAll('b')).toHaveLength(0);

    // Request UUIDs must never be displayed or leaked into attributes/DOM.
    expect(wrapper.text()).not.toContain(uuid1);
    expect(wrapper.text()).not.toContain(uuid2);
    expect(wrapper.html()).not.toContain(uuid1);
    expect(wrapper.html()).not.toContain(uuid2);
  });

  it('has no action inputs, no browser storage writes, no auto-retry timers, and no raw HTML directives or network calls', () => {
    sessionStorage.clear();
    localStorage.clear();
    const setTimeoutSpy = vi.spyOn(globalThis, 'setTimeout');
    const setIntervalSpy = vi.spyOn(globalThis, 'setInterval');

    try {
      const wrapper = mount(AiNarrativePanel, {
        props: {
          snapshot: {
            roomId: 'room-1',
            sequence: 1,
            entries: [
              {
                sequence: 1,
                requestId: '550e8400-e29b-41d4-a716-446655440010',
                baseRevision: 3,
                narrative: 'The clock strikes midnight.',
              },
            ],
          },
          status: 'failed',
        },
      });

      expect(wrapper.findAll('input, textarea, form, button')).toHaveLength(0);
      expect(sessionStorage.length).toBe(0);
      expect(localStorage.length).toBe(0);
      expect(setTimeoutSpy).not.toHaveBeenCalled();
      expect(setIntervalSpy).not.toHaveBeenCalled();
      expect(wrapper.emitted()).toEqual({});
    } finally {
      setTimeoutSpy.mockRestore();
      setIntervalSpy.mockRestore();
    }

    const componentSource = readFileSync(
      resolve(process.cwd(), 'src/components/AiNarrativePanel.vue'),
      'utf8',
    );
    expect(componentSource).not.toContain('v-html');
    expect(componentSource).not.toContain('innerHTML');
    expect(componentSource).not.toContain('fetch(');
    expect(componentSource).not.toContain('../api/');
    expect(componentSource).toContain('white-space: pre-wrap');
  });

  it('renders readable timeline metadata, speaker/public badges, latest highlight, and bounded archive notice', () => {
    const firstWindowWrapper = mount(AiNarrativePanel, {
      props: {
        snapshot: {
          roomId: 'room-1',
          sequence: 2,
          entries: [
            {
              sequence: 1,
              requestId: '550e8400-e29b-41d4-a716-446655440101',
              baseRevision: 4,
              narrative: '雾气沿着栈桥蔓延。',
            },
            {
              sequence: 2,
              requestId: '550e8400-e29b-41d4-a716-446655440102',
              baseRevision: 5,
              narrative: '仓库门后传来低沉的敲击声。',
            },
          ],
        },
      },
    });

    expect(firstWindowWrapper.get('[data-testid="ai-narrative-public-badge"]').text()).toContain('全员可见');
    expect(firstWindowWrapper.get('[data-testid="ai-narrative-timeline-summary"]').text()).toContain('共 2 条公开叙事');
    expect(firstWindowWrapper.find('[data-testid="ai-narrative-archive-note"]').exists()).toBe(false);

    const speakers = firstWindowWrapper.findAll('[data-testid="ai-narrative-entry-speaker"]');
    expect(speakers).toHaveLength(2);
    expect(speakers[0].text()).toBe('AI 守秘人');
    expect(speakers[1].text()).toBe('AI 守秘人');

    const latestBadges = firstWindowWrapper.findAll('[data-testid="ai-narrative-entry-latest"]');
    expect(latestBadges).toHaveLength(1);
    expect(latestBadges[0].text()).toBe('最新');
    expect(firstWindowWrapper.get('[data-testid="ai-narrative-entry-1"]').classes()).not.toContain('narrative-entry--latest');
    expect(firstWindowWrapper.get('[data-testid="ai-narrative-entry-2"]').classes()).toContain('narrative-entry--latest');

    const archivedWindowWrapper = mount(AiNarrativePanel, {
      props: {
        snapshot: {
          roomId: 'room-1',
          sequence: 40,
          entries: [
            {
              sequence: 39,
              requestId: '550e8400-e29b-41d4-a716-446655440139',
              baseRevision: 18,
              narrative: '钟楼指针逼近午夜。',
            },
            {
              sequence: 40,
              requestId: '550e8400-e29b-41d4-a716-446655440140',
              baseRevision: 19,
              narrative: '潮水彻底吞没了石阶。',
            },
          ],
        },
      },
    });

    expect(archivedWindowWrapper.get('[data-testid="ai-narrative-archive-note"]').text()).toContain('归档');
    expect(archivedWindowWrapper.get('[data-testid="ai-narrative-entry-40"]').classes()).toContain('narrative-entry--latest');
  });

  it('shows non-streaming pending explanation and role-aligned retry guidance without adding interactive controls', () => {
    const pendingWrapper = mount(AiNarrativePanel, {
      props: { snapshot: null, busy: true },
    });
    expect(pendingWrapper.get('[data-testid="ai-narrative-pending-note"]').text()).toContain('一次性展示完整公开叙事');
    expect(pendingWrapper.findAll('input, textarea, form, button')).toHaveLength(0);

    const hostUnavailable = mount(AiNarrativePanel, {
      props: { snapshot: null, status: 'unavailable', isHost: true },
    });
    expect(hostUnavailable.get('[data-testid="ai-narrative-status"]').text()).toBe('AI 守秘人叙事暂不可用。');
    expect(hostUnavailable.get('[data-testid="ai-narrative-status-guidance"]').text()).toContain('房主 AI 模型配置');

    const memberUnavailable = mount(AiNarrativePanel, {
      props: { snapshot: null, status: 'unavailable', isHost: false },
    });
    expect(memberUnavailable.get('[data-testid="ai-narrative-status-guidance"]').text()).toContain('等待房主');

    const hostFailed = mount(AiNarrativePanel, {
      props: { snapshot: null, status: 'failed', isHost: true },
    });
    expect(hostFailed.get('[data-testid="ai-narrative-status-guidance"]').text()).toContain('不会自动重试');
    expect(hostFailed.get('[data-testid="ai-narrative-status-guidance"]').text()).toContain('生成守秘人叙事');

    const memberRejected = mount(AiNarrativePanel, {
      props: { snapshot: null, status: 'rejected', isHost: false },
    });
    expect(memberRejected.get('[data-testid="ai-narrative-status-guidance"]').text()).toContain('等待房主');

    const staleWrapper = mount(AiNarrativePanel, {
      props: { snapshot: null, status: 'stale', isHost: false },
    });
    expect(staleWrapper.get('[data-testid="ai-narrative-status-guidance"]').text()).toContain('不会自动重放');

    const unknownStatus = mount(AiNarrativePanel, {
      props: { snapshot: null, status: 'raw_secret_code' as unknown as AiNarrativeSafeStatus, isHost: true },
    });
    expect(unknownStatus.find('[data-testid="ai-narrative-status-guidance"]').exists()).toBe(false);
    expect(unknownStatus.text()).not.toContain('raw_secret_code');
  });
});

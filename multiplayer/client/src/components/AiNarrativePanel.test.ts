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
    expect(nullWrapper.get('[data-testid="ai-narrative-empty"]').text()).toContain('No public Keeper narration yet.');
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

    expect(emptyWrapper.get('[data-testid="ai-narrative-sequence"]').text()).toContain('SEQ 0');
    expect(emptyWrapper.get('[data-testid="ai-narrative-empty"]').text()).toContain('No public Keeper narration yet.');
  });

  it('renders pending indication when busy or status is pending and maps safe statuses without echoing raw errors', () => {
    const busyWrapper = mount(AiNarrativePanel, {
      props: { snapshot: null, busy: true },
    });

    expect(busyWrapper.get('[data-testid="ai-narrative-panel"]').attributes('aria-busy')).toBe('true');
    expect(busyWrapper.get('[data-testid="ai-narrative-pending"]').text()).toContain('Keeper narration is being prepared');
    expect(busyWrapper.find('[data-testid="ai-narrative-status"]').exists()).toBe(false);

    const rawProviderLeak = 'HTTP 502 upstream OpenAI key sk-secret-12345 stacktrace';
    const unsafeStatusWrapper = mount(AiNarrativePanel, {
      props: {
        snapshot: null,
        status: rawProviderLeak as unknown as AiNarrativeSafeStatus,
      },
    });

    expect(unsafeStatusWrapper.get('[data-testid="ai-narrative-status"]').text()).toBe(
      'Narration is temporarily unavailable.',
    );
    expect(unsafeStatusWrapper.text()).not.toContain(rawProviderLeak);
    expect(unsafeStatusWrapper.html()).not.toContain('sk-secret-12345');

    const pendingStatusWrapper = mount(AiNarrativePanel, {
      props: { snapshot: null, status: 'pending' },
    });
    expect(pendingStatusWrapper.get('[data-testid="ai-narrative-panel"]').attributes('aria-busy')).toBe('true');
    expect(pendingStatusWrapper.get('[data-testid="ai-narrative-pending"]').text()).toContain('Keeper narration is being prepared');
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
      'Narration was skipped because the room state changed.',
    );

    const failedWrapper = mount(AiNarrativePanel, {
      props: { snapshot: null, status: 'failed' },
    });
    expect(failedWrapper.get('[data-testid="ai-narrative-status"]').attributes('role')).toBe('alert');
    expect(failedWrapper.get('[data-testid="ai-narrative-status"]').text()).toBe(
      'Narration could not be completed. Try again later.',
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
});

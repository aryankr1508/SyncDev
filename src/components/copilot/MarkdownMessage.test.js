import React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, test, vi } from 'vitest';
import MarkdownMessage from './MarkdownMessage';

afterEach(() => {
    vi.restoreAllMocks();
});

describe('MarkdownMessage', () => {
    test('renders headings, lists and inline code as structure, not raw markdown', () => {
        const { container } = render(
            <MarkdownMessage content={'## What it costs\n\n- first point with `fib(n)`\n- second point\n\nDone.'} />
        );

        expect(screen.getByRole('heading', { name: 'What it costs' })).toBeTruthy();
        expect(container.querySelectorAll('li')).toHaveLength(2);
        expect(container.querySelector('li code')?.textContent).toBe('fib(n)');
        expect(container.querySelector('li code')?.closest('pre')).toBeNull();
        expect(container.textContent).not.toContain('##');
        expect(container.textContent).not.toContain('`');
    });

    test('puts fenced code in its own block with a language label and a copy button', () => {
        const { container } = render(
            <MarkdownMessage content={'Use this:\n\n```python\ndef f():\n    return 1\n```\n\nThen run it.'} />
        );

        expect(screen.getByText('python')).toBeTruthy();
        expect(screen.getByRole('button', { name: 'Copy' })).toBeTruthy();
        const code = container.querySelector('pre code');
        expect(code?.textContent).toBe('def f():\n    return 1');
        // The sentences around the block stay prose, outside the code card.
        expect(screen.getByText('Use this:').closest('pre')).toBeNull();
        expect(screen.getByText('Then run it.').closest('pre')).toBeNull();
    });

    test('copies a code block to the clipboard', async () => {
        const writeText = vi.fn().mockResolvedValue(undefined);
        Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
        render(<MarkdownMessage content={'```js\nconsole.log(1)\n```'} />);

        fireEvent.click(screen.getByRole('button', { name: 'Copy' }));

        await waitFor(() => expect(writeText).toHaveBeenCalledWith('console.log(1)'));
        expect(await screen.findByRole('button', { name: 'Copied' })).toBeTruthy();
    });

    test('renders a code fence that is still open while the answer streams', () => {
        const { container } = render(<MarkdownMessage content={'Here:\n\n```python\nprint("hel'} />);
        expect(container.querySelector('pre code')?.textContent).toContain('print("hel');
    });

    test('shows raw HTML as text instead of executing or rendering it', () => {
        const { container } = render(
            <MarkdownMessage content={'<script>window.__pwned = 1</script>\n\n<img src=x onerror="window.__pwned = 2">'} />
        );

        expect(container.querySelector('script')).toBeNull();
        expect(container.querySelector('img')).toBeNull();
        expect(window.__pwned).toBeUndefined();
    });

    test('only allows http(s) links and opens them safely', () => {
        const { container } = render(
            <MarkdownMessage content={'[ok](https://example.com/docs) and [bad](javascript:alert(1)) and [data](data:text/html;base64,AAAA)'} />
        );

        const anchors = container.querySelectorAll('a');
        expect(anchors).toHaveLength(1);
        expect(anchors[0].getAttribute('href')).toBe('https://example.com/docs');
        expect(anchors[0].getAttribute('rel')).toBe('noopener noreferrer');
        expect(anchors[0].getAttribute('target')).toBe('_blank');
        expect(container.textContent).toContain('bad');
    });

    test('never loads remote images', () => {
        const { container } = render(<MarkdownMessage content={'![tracking pixel](https://evil.example/x.png?code=secret)'} />);

        expect(container.querySelector('img')).toBeNull();
        expect(container.textContent).toContain('tracking pixel');
    });
});

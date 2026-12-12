import React from 'react';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import CopilotDrawer from './CopilotDrawer';

describe('CopilotDrawer', () => {
    const originalFetch = global.fetch;

    beforeEach(() => {
        global.fetch = vi.fn().mockImplementation((url, options) => {
            if (url.includes('/copilot/messages')) {
                return Promise.resolve({ ok: true, json: async () => ({ messages: [] }) });
            }
            if (url.includes('/copilot/chat')) {
                const body = JSON.parse(options?.body || '{}');
                if (body.useDocs || (body.prompt || '').includes('@docs')) {
                    return Promise.resolve({
                        ok: true,
                        json: async () => ({
                            visibility: 'private',
                            copilotMode: 'ask',
                            content: 'Use Sliding Window per guide.',
                            citations: [
                                {
                                    chunkId: 'c1',
                                    title: 'Algorithms Guide',
                                    headingPath: 'Window Patterns',
                                },
                            ],
                            modelUsed: 'ollama/qwen2.5-coder:7b',
                        }),
                    });
                }

                return Promise.resolve({
                    ok: true,
                    json: async () => ({
                        visibility: 'private',
                        copilotMode: 'edit',
                        content: 'Fix subtraction typo',
                        modelUsed: 'ollama/qwen2.5-coder:7b',
                        proposal: {
                            proposalId: 'prop-1',
                            plan: 'Fix subtraction typo',
                            stale: false,
                            hunks: [{ originalSnippet: 'a - b', replacementSnippet: 'a + b', reason: 'fix' }],
                        },
                    }),
                });
            }
            if (url.includes('/copilot/apply')) {
                return Promise.resolve({
                    ok: true,
                    json: async () => ({ applied: true, code: 'return a + b;', revision: 'ai-2' }),
                });
            }
            return Promise.resolve({ ok: true, json: async () => ({}) });
        });
    });

    afterEach(() => {
        global.fetch = originalFetch;
    });

    it('disables Edit mode for interview participant under hints-only', () => {
        render(
            <CopilotDrawer
                open
                onClose={vi.fn()}
                roomId="room-1"
                clientId="cand-1"
                clientToken="tok-1"
                currentRole="participant"
                aiPolicy="hints-only"
            />
        );

        expect(screen.getByRole('button', { name: 'Edit' })).toBeDisabled();
        expect(screen.getByRole('button', { name: 'Ask' })).not.toBeDisabled();
    });

    it('renders structured diff proposal and applies snippet-anchored hunk', async () => {
        const onAppliedCode = vi.fn();
        render(
            <CopilotDrawer
                open
                onClose={vi.fn()}
                roomId="room-1"
                clientId="host-1"
                clientToken="tok-1"
                currentRole="host"
                aiPolicy="copilot"
                code="return a - b;"
                onAppliedCode={onAppliedCode}
            />
        );

        fireEvent.click(screen.getByRole('button', { name: 'Edit' }));
        fireEvent.change(screen.getByPlaceholderText(/Describe the edit/i), {
            target: { value: 'Fix bug' },
        });
        fireEvent.click(screen.getByRole('button', { name: 'Send' }));

        await waitFor(() => expect(screen.getByRole('button', { name: 'Accept' })).toBeInTheDocument());
        fireEvent.click(screen.getByRole('button', { name: 'Accept' }));

        await waitFor(() => expect(onAppliedCode).toHaveBeenCalledWith('return a + b;', 'ai-2'));
    });

    it('sends @docs flag and renders grounded knowledge citations', async () => {
        render(
            <CopilotDrawer
                open
                onClose={vi.fn()}
                roomId="room-1"
                clientId="host-1"
                clientToken="tok-1"
                currentRole="host"
                aiPolicy="copilot"
            />
        );

        fireEvent.click(screen.getByRole('checkbox', { name: '@docs' }));
        fireEvent.change(screen.getByPlaceholderText(/Ask Copilot/i), {
            target: { value: 'How do I optimize subarray sum?' },
        });
        fireEvent.click(screen.getByRole('button', { name: 'Send' }));

        await waitFor(() =>
            expect(screen.getByLabelText('Knowledge citations')).toHaveTextContent(
                'Algorithms Guide · Window Patterns'
            )
        );
    });
});

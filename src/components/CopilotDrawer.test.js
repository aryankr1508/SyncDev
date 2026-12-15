import React from 'react';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import toast from 'react-hot-toast';
import CopilotDrawer from './CopilotDrawer';

vi.mock('react-hot-toast', () => ({ default: { error: vi.fn(), success: vi.fn() } }));

const sse = (event, data) => `event: ${event}\ndata: ${JSON.stringify(data)}\n\n`;

// A fetch Response stand-in whose body can be fed chunk by chunk, so tests can observe the UI between chunks.
const manualStream = (signal) => {
    const encoder = new TextEncoder();
    const pending = [];
    let waiter = null;
    let finished = false;

    const settle = () => {
        if (!waiter) return;
        if (pending.length) {
            const { resolve } = waiter;
            waiter = null;
            resolve({ done: false, value: pending.shift() });
        } else if (finished) {
            const { resolve } = waiter;
            waiter = null;
            resolve({ done: true, value: undefined });
        }
    };

    signal?.addEventListener('abort', () => {
        finished = true;
        if (waiter) {
            const { reject } = waiter;
            waiter = null;
            reject(Object.assign(new Error('The operation was aborted.'), { name: 'AbortError' }));
        }
    });

    return {
        push: (text) => {
            pending.push(encoder.encode(text));
            settle();
        },
        end: () => {
            finished = true;
            settle();
        },
        response: {
            ok: true,
            body: {
                getReader: () => ({
                    read: () =>
                        new Promise((resolve, reject) => {
                            waiter = { resolve, reject };
                            settle();
                        }),
                }),
            },
        },
    };
};

describe('CopilotDrawer', () => {
    const originalFetch = global.fetch;

    beforeEach(() => {
        vi.clearAllMocks();
        global.fetch = vi.fn().mockImplementation((url, options) => {
            if (url.includes('/copilot/chat/stream')) {
                const body = JSON.parse(options?.body || '{}');
                const stream = manualStream(options?.signal);
                if (body.useDocs || (body.prompt || '').includes('@docs')) {
                    stream.push(sse('citation', { citations: [{ chunkId: 'c1', title: 'Algorithms Guide', headingPath: 'Window Patterns' }] }));
                    stream.push(sse('token', { text: 'Use Sliding Window per guide.' }));
                    stream.push(
                        sse('done', {
                            visibility: 'private',
                            copilotMode: 'ask',
                            content: 'Use Sliding Window per guide.',
                            citations: [{ chunkId: 'c1', title: 'Algorithms Guide', headingPath: 'Window Patterns' }],
                            modelUsed: 'ollama/qwen2.5-coder:7b',
                        })
                    );
                    stream.end();
                    return Promise.resolve(stream.response);
                }

                // Any other Ask prompt: the test drives the stream itself through `global.__stream`.
                global.__stream = stream;
                return Promise.resolve(stream.response);
            }
            if (url.includes('/copilot/runs') && options?.method === 'POST' && !url.includes('/cancel')) {
                return Promise.resolve({
                    ok: true,
                    json: async () => ({ aiRunId: 'run-1', status: 'queued', workflow: 'copilot-agent' }),
                });
            }
            if (url.includes('/copilot/runs/run-1')) {
                return Promise.resolve({
                    ok: true,
                    json: async () => ({
                        aiRunId: 'run-1',
                        workflow: 'copilot-agent',
                        status: 'completed',
                        modelUsed: 'ollama/qwen2.5-coder:7b',
                        steps: [{ stepId: 's1', stepOrder: 1, kind: 'plan', summary: 'Fix operator' }],
                        proposalId: 'prop-agent-1',
                        proposalStatus: 'verified',
                        verificationSummary: 'Verified: 2/2 tests passed',
                        proposal: {
                            proposalId: 'prop-agent-1',
                            plan: 'Verified fix',
                            stale: false,
                            hunks: [{ originalSnippet: 'a - b', replacementSnippet: 'a + b', reason: 'fix' }],
                        },
                    }),
                });
            }
            if (url.includes('/copilot/messages')) {
                return Promise.resolve({ ok: true, json: async () => ({ messages: [] }) });
            }
            if (url.includes('/copilot/chat')) {
                // Edit mode still uses the request/response endpoint (its patch is only useful when complete).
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
        delete global.__stream;
    });

    const renderHostDrawer = () =>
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

    const ask = (text) => {
        fireEvent.change(screen.getByPlaceholderText(/Ask Copilot/i), { target: { value: text } });
        fireEvent.click(screen.getByRole('button', { name: 'Send' }));
    };

    it('shows the answer as it streams and formats it once complete', async () => {
        renderHostDrawer();
        ask('/explain');

        expect(await screen.findByRole('status')).toHaveTextContent('Thinking');
        await waitFor(() => expect(global.__stream).toBeDefined());

        global.__stream.push(sse('token', { text: '## Cost\n\nIt is ' }));
        expect(await screen.findByRole('heading', { name: 'Cost' })).toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'Stop' })).toBeInTheDocument();
        expect(screen.queryByRole('button', { name: 'Send' })).not.toBeInTheDocument();

        global.__stream.push(sse('token', { text: '`O(n)`.' }));
        global.__stream.push(
            sse('done', {
                visibility: 'private',
                copilotMode: 'ask',
                content: '## Cost\n\nIt is `O(n)`.',
                modelUsed: 'openai/qwen/qwen4-35b-a3b',
            })
        );
        global.__stream.end();

        await waitFor(() => expect(screen.getByRole('button', { name: 'Send' })).toBeInTheDocument());
        expect(screen.getByText('O(n)').tagName).toBe('CODE');
        expect(screen.getByText('openai/qwen/qwen4-35b-a3b')).toBeInTheDocument();
        expect(screen.queryByRole('button', { name: 'Stop' })).not.toBeInTheDocument();
    });

    it('keeps the text received so far when Stop is pressed', async () => {
        renderHostDrawer();
        ask('/refactor');
        await waitFor(() => expect(global.__stream).toBeDefined());

        global.__stream.push(sse('token', { text: 'Half an answer' }));
        expect(await screen.findByText('Half an answer')).toBeInTheDocument();

        fireEvent.click(screen.getByRole('button', { name: 'Stop' }));

        await waitFor(() => expect(screen.getByRole('button', { name: 'Send' })).toBeInTheDocument());
        expect(screen.getByText('Half an answer')).toBeInTheDocument();
        expect(screen.getByText('Stopped')).toBeInTheDocument();
        expect(toast.error).not.toHaveBeenCalled();
    });

    it('keeps the partial answer and reports the reason when the server ends the stream with an error', async () => {
        renderHostDrawer();
        ask('/complexity');
        await waitFor(() => expect(global.__stream).toBeDefined());

        global.__stream.push(sse('token', { text: 'Partial reply' }));
        global.__stream.push(sse('error', { message: 'The AI response was interrupted (timed out).', correlationId: 'c-1' }));
        global.__stream.end();

        await waitFor(() => expect(toast.error).toHaveBeenCalledWith('The AI response was interrupted (timed out).'));
        expect(screen.getByText('Partial reply')).toBeInTheDocument();
        expect(screen.getByText(/partial reply kept/i)).toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'Send' })).toBeInTheDocument();
    });

    it('removes the placeholder and shows the server message when nothing was generated', async () => {
        renderHostDrawer();
        ask('/fix');
        await waitFor(() => expect(global.__stream).toBeDefined());

        global.__stream.push(sse('error', { message: 'AI providers unavailable: cloud fallback is rate limited.' }));
        global.__stream.end();

        await waitFor(() =>
            expect(toast.error).toHaveBeenCalledWith('AI providers unavailable: cloud fallback is rate limited.')
        );
        expect(screen.queryByRole('status')).not.toBeInTheDocument();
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

    it('runs Agent mode workflow and displays verified patch', async () => {
        render(
            <CopilotDrawer
                open
                onClose={vi.fn()}
                roomId="room-1"
                clientId="host-1"
                clientToken="tok-1"
                currentRole="host"
                aiPolicy="agent"
                code="return a - b;"
            />
        );

        fireEvent.click(screen.getByRole('button', { name: 'Agent' }));
        fireEvent.change(screen.getByPlaceholderText(/Give the agent a task/i), {
            target: { value: 'Fix failing test' },
        });
        fireEvent.click(screen.getByRole('button', { name: 'Send' }));

        await waitFor(() => expect(screen.getByText(/Verified: 2\/2 tests passed/i)).toBeInTheDocument());
        expect(screen.getByRole('button', { name: 'Accept' })).toBeInTheDocument();
    });
});

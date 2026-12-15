import React, { useEffect, useRef, useState } from 'react';
import toast from 'react-hot-toast';
import { t } from '../i18n/messages';
import MarkdownMessage from './copilot/MarkdownMessage';
import {
    applyAiProposal,
    assistCode,
    cancelAgentRun,
    chatCopilot,
    getAgentRun,
    getAuthState,
    getModelHub,
    listCopilotMessages,
    saveAiBudget,
    saveAiProvider,
    saveAiRoute,
    startAgentRun,
    streamCopilot,
    testAiProvider,
    verifyAiProposal,
} from '../utils/productApi';

const inputClass =
    'w-full rounded-lg border border-slate-200 bg-white px-2.5 py-1.5 text-xs text-slate-800 outline-none focus:border-sync dark:border-[#29344e] dark:bg-[#0a1023] dark:text-slate-100';

const SLASH_CHIPS = ['/fix', '/explain', '/refactor', '/complexity', '@docs'];

const WIDTH_STORAGE_KEY = 'syncdev.copilot.width';
const MIN_WIDTH = 380;
const DEFAULT_WIDTH = 480;
const PARTIAL_MODEL_MARKER = 'partial';

const clampWidth = (value) =>
    Math.min(Math.max(value, MIN_WIDTH), Math.max(MIN_WIDTH, Math.round(window.innerWidth * 0.8)));

const readStoredWidth = () => {
    try {
        const stored = Number(window.localStorage.getItem(WIDTH_STORAGE_KEY));
        return stored ? clampWidth(stored) : DEFAULT_WIDTH;
    } catch (error) {
        return DEFAULT_WIDTH;
    }
};

const CopilotDrawer = ({
    open,
    onClose,
    roomId,
    clientId,
    clientToken,
    currentRole,
    aiPolicy = 'hints-only',
    language = 'javascript',
    code = '',
    baseRevision = '',
    latestStderr = '',
    canEdit = true,
    onAppliedCode,
    ghostEnabled,
    onToggleGhost,
    initialPrompt = '',
    socket,
}) => {
    const [mode, setMode] = useState('ask');
    const [visibility, setVisibility] = useState('private');
    const [prompt, setPrompt] = useState('');
    const [includeOutput, setIncludeOutput] = useState(Boolean(latestStderr));
    const [useDocs, setUseDocs] = useState(false);
    const [messages, setMessages] = useState([]);
    const [busy, setBusy] = useState(false);
    const [showModelHub, setShowModelHub] = useState(false);
    const [workspaceId, setWorkspaceId] = useState('');
    const [hubConfig, setHubConfig] = useState(null);
    const [providerDraft, setProviderDraft] = useState({
        providerType: 'ollama',
        displayName: 'Local Ollama',
        baseUrl: 'http://localhost:11434',
        apiKey: '',
    });
    const [testModels, setTestModels] = useState([]);
    const [lastPrePatchCode, setLastPrePatchCode] = useState('');
    const [activeRun, setActiveRun] = useState(null);
    const [streaming, setStreaming] = useState(false);
    const [width, setWidth] = useState(readStoredWidth);
    const historyLoadedForRef = useRef('');
    const widthRef = useRef(width);
    const streamAbortRef = useRef(null);
    const scrollRef = useRef(null);
    const stickToBottomRef = useRef(true);

    // Stop an in-flight answer if the drawer is unmounted (room left), so the server stops generating too.
    useEffect(() => () => streamAbortRef.current?.abort(), []);

    // Keep the newest text in view while an answer streams, unless the reader scrolled up to re-read something.
    useEffect(() => {
        const el = scrollRef.current;
        if (el && stickToBottomRef.current) {
            el.scrollTop = el.scrollHeight;
        }
    }, [messages]);

    const onMessagesScroll = () => {
        const el = scrollRef.current;
        if (el) {
            stickToBottomRef.current = el.scrollHeight - el.scrollTop - el.clientHeight < 48;
        }
    };

    const applyWidth = (next, persist) => {
        const clamped = clampWidth(next);
        widthRef.current = clamped;
        setWidth(clamped);
        if (persist) {
            try {
                window.localStorage.setItem(WIDTH_STORAGE_KEY, String(clamped));
            } catch (error) {
                // Storage can be unavailable (private mode); the width just won't be remembered.
            }
        }
    };

    const startResize = (event) => {
        event.preventDefault();
        const startX = event.clientX;
        const startWidth = widthRef.current;
        const onMove = (moveEvent) => applyWidth(startWidth + (startX - moveEvent.clientX), false);
        const onUp = () => {
            window.removeEventListener('pointermove', onMove);
            window.removeEventListener('pointerup', onUp);
            applyWidth(widthRef.current, true);
        };
        window.addEventListener('pointermove', onMove);
        window.addEventListener('pointerup', onUp);
    };

    const onResizeKey = (event) => {
        if (event.key === 'ArrowLeft') applyWidth(widthRef.current + 24, true);
        if (event.key === 'ArrowRight') applyWidth(widthRef.current - 24, true);
    };

    const canEditMode =
        currentRole === 'host' ||
        (currentRole === 'participant' && (aiPolicy === 'copilot' || aiPolicy === 'agent'));

    useEffect(() => {
        if (initialPrompt) {
            setPrompt(initialPrompt);
        }
    }, [initialPrompt]);

    useEffect(() => {
        // Reopening the drawer keeps the in-memory thread (including an answer that is still streaming), so history
        // is fetched once per room.
        if (!open || !roomId || !clientId || !clientToken || historyLoadedForRef.current === roomId) return undefined;
        let cancelled = false;
        listCopilotMessages(roomId, { clientId, clientToken })
            .then((data) => {
                if (cancelled) return;
                historyLoadedForRef.current = roomId;
                // The fetch started before anything typed while it loaded, so history goes first and the
                // messages created locally in the meantime are kept rather than overwritten.
                setMessages((cur) => [...(data.messages || []), ...cur]);
            })
            .catch(() => undefined);
        return () => {
            cancelled = true;
        };
    }, [open, roomId, clientId, clientToken]);

    useEffect(() => {
        if (!socket) return undefined;
        const onCopilotUpdate = (payload) => {
            if (!payload || payload.visibility !== 'shared') return;
            setMessages((cur) => [
                ...cur,
                {
                    messageId: `rt-${Date.now()}`,
                    senderRole: 'assistant',
                    authorName: 'SyncDev Copilot',
                    visibility: 'shared',
                    copilotMode: payload.copilotMode || 'ask',
                    content: payload.content || '',
                    proposal: payload.proposal || null,
                    citations: payload.citations || [],
                    modelUsed: payload.modelUsed || '',
                },
            ]);
        };
        socket.on?.('copilot-update', onCopilotUpdate);
        return () => socket.off?.('copilot-update', onCopilotUpdate);
    }, [socket]);

    const openModelHub = async () => {
        const next = !showModelHub;
        setShowModelHub(next);
        if (!next) return;
        try {
            const me = await getAuthState();
            const wsId = me?.workspaces?.[0]?.workspaceId || '';
            setWorkspaceId(wsId);
            if (wsId) {
                const cfg = await getModelHub(wsId);
                setHubConfig(cfg);
            }
        } catch (err) {
            toast.error(err.message);
        }
    };

    // Streams an Ask-mode answer into a placeholder message so text appears as the model writes it.
    // Stop keeps what has been received; an error keeps it too (the server also stores the partial answer).
    const streamAnswer = async (chatPayload) => {
        const pendingId = `a-${Date.now()}`;
        const controller = new AbortController();
        streamAbortRef.current = controller;
        stickToBottomRef.current = true;
        setStreaming(true);

        const update = (changes) =>
            setMessages((cur) => cur.map((m) => (m.messageId === pendingId ? { ...m, ...changes } : m)));
        const dropIfEmpty = () =>
            setMessages((cur) => cur.filter((m) => !(m.messageId === pendingId && !m.content)));

        setMessages((cur) => [
            ...cur,
            {
                messageId: pendingId,
                senderRole: 'assistant',
                authorName: 'SyncDev Copilot',
                visibility: chatPayload.threadVisibility,
                copilotMode: chatPayload.copilotMode,
                content: '',
                streaming: true,
            },
        ]);

        try {
            const reply = await streamCopilot(roomId, chatPayload, {
                signal: controller.signal,
                onToken: (piece) =>
                    setMessages((cur) =>
                        cur.map((m) => (m.messageId === pendingId ? { ...m, content: m.content + piece } : m))
                    ),
                onCitation: (citations) => update({ citations }),
            });
            update({
                streaming: false,
                visibility: reply.visibility,
                copilotMode: reply.copilotMode,
                content: reply.content,
                proposal: reply.proposal,
                citations: reply.citations || [],
                modelUsed: reply.modelUsed,
            });
        } catch (error) {
            if (error.name === 'AbortError') {
                update({ streaming: false, stopped: true });
            } else {
                update({ streaming: false, interrupted: true });
                toast.error(error.message);
            }
            dropIfEmpty();
        } finally {
            streamAbortRef.current = null;
            setStreaming(false);
        }
    };

    const sendChat = async (event) => {
        event.preventDefault();
        if (!prompt.trim() || busy) return;
        const text = prompt.trim();
        setPrompt('');
        setMessages((cur) => [
            ...cur,
            {
                messageId: `u-${Date.now()}`,
                senderRole: 'user',
                authorName: 'You',
                visibility,
                copilotMode: mode,
                content: text,
            },
        ]);
        setBusy(true);
        try {
            if (mode === 'agent') {
                const workflow = latestStderr ? 'fix-verify' : 'copilot-agent';
                const started = await startAgentRun(roomId, {
                    clientId,
                    clientToken,
                    workflow,
                    prompt: text,
                    language,
                    stderr: latestStderr || '',
                });
                let snapshot = { aiRunId: started.aiRunId, workflow, status: started.status, steps: [] };
                setActiveRun(snapshot);

                for (let attempt = 0; attempt < 25; attempt += 1) {
                    if (attempt > 0) {
                        await new Promise((resolve) => setTimeout(resolve, 900));
                    }
                    snapshot = await getAgentRun(roomId, started.aiRunId, { clientId, clientToken });
                    setActiveRun(snapshot);
                    if (['completed', 'failed', 'cancelled'].includes(snapshot.status)) {
                        break;
                    }
                }

                if (snapshot.status === 'completed' && snapshot.proposalId && snapshot.proposalStatus === 'pending_verification') {
                    const verified = await verifyAiProposal(roomId, {
                        clientId,
                        clientToken,
                        proposalId: snapshot.proposalId,
                    });
                    snapshot = await getAgentRun(roomId, started.aiRunId, { clientId, clientToken });
                    setActiveRun(snapshot);
                    if (!verified.verified) {
                        toast.error('Agent patch did not pass verification tests');
                    }
                }

                setMessages((cur) => [
                    ...cur,
                    {
                        messageId: `ag-${Date.now()}`,
                        senderRole: 'assistant',
                        authorName: `Agent (${snapshot.workflow})`,
                        visibility: 'private',
                        copilotMode: 'agent',
                        content: snapshot.steps?.map((s) => `- **${s.kind}** — ${s.summary}`).join('\n') || `Run ${snapshot.status}`,
                        proposal: snapshot.proposal
                            ? {
                                ...snapshot.proposal,
                                plan: snapshot.verificationSummary || snapshot.proposal.plan || 'Agent verified patch',
                            }
                            : null,
                        modelUsed: snapshot.modelUsed || '',
                    },
                ]);
                return;
            }

            const chatPayload = {
                clientId,
                clientToken,
                prompt: text,
                copilotMode: mode,
                threadVisibility: visibility,
                language,
                latestOutput: includeOutput ? latestStderr : '',
                baseRevision,
                useDocs,
            };

            if (mode !== 'edit') {
                await streamAnswer(chatPayload);
                return;
            }

            // Edit mode returns a structured patch that is only meaningful once complete, so it is not streamed.
            const reply = await chatCopilot(roomId, chatPayload);
            setMessages((cur) => [
                ...cur,
                {
                    messageId: `a-${Date.now()}`,
                    senderRole: 'assistant',
                    authorName: 'SyncDev Copilot',
                    visibility: reply.visibility,
                    copilotMode: reply.copilotMode,
                    content: reply.content,
                    proposal: reply.proposal,
                    citations: reply.citations || [],
                    modelUsed: reply.modelUsed,
                },
            ]);
        } catch (error) {
            toast.error(error.message);
        } finally {
            setBusy(false);
        }
    };

    const acceptProposal = async (proposal) => {
        if (!canEdit) {
            toast.error('Your room role cannot apply AI edits');
            return;
        }
        try {
            setLastPrePatchCode(code);
            const result = await applyAiProposal(roomId, {
                clientId,
                clientToken,
                proposalId: proposal.proposalId,
                summary: proposal.plan,
                hunks: proposal.hunks,
            });
            onAppliedCode?.(result.code, result.revision);
            setMessages((cur) =>
                cur.map((m) =>
                    m.proposal?.proposalId === proposal.proposalId
                        ? { ...m, proposal: { ...m.proposal, status: 'applied' } }
                        : m
                )
            );
            toast.success('AI patch applied with undo snapshot');
        } catch (error) {
            if (error.message.toLowerCase().includes('stale') || error.message.toLowerCase().includes('anchor')) {
                setMessages((cur) =>
                    cur.map((m) =>
                        m.proposal?.proposalId === proposal.proposalId
                            ? { ...m, proposal: { ...m.proposal, stale: true } }
                            : m
                    )
                );
            }
            toast.error(error.message);
        }
    };

    const runQuickFixChip = async () => {
        if (!latestStderr) return;
        setBusy(true);
        try {
            const res = await assistCode(roomId, {
                clientId,
                clientToken,
                assistKind: 'fix-chip',
                language,
                code,
                stderr: latestStderr,
            });
            setMessages((cur) => [
                ...cur,
                {
                    messageId: `fx-${Date.now()}`,
                    senderRole: 'assistant',
                    authorName: 'Fix Chip',
                    visibility: 'private',
                    copilotMode: 'edit',
                    content: res.content,
                    proposal: res.proposal,
                    modelUsed: res.modelUsed,
                },
            ]);
        } catch (error) {
            toast.error(error.message);
        } finally {
            setBusy(false);
        }
    };

    if (!open) return null;

    return (
        <>
            <button
                type="button"
                aria-label="Close copilot drawer"
                tabIndex={-1}
                className="fixed inset-0 z-40 cursor-default bg-transparent"
                onClick={onClose}
            />
            <aside
                aria-label="SyncDev Copilot"
                style={{ width: `${width}px` }}
                className="absolute inset-y-0 right-0 z-50 flex max-w-full flex-col border-l border-slate-200 bg-white/98 shadow-[-24px_0_70px_rgba(30,45,70,0.18)] backdrop-blur-xl dark:border-[#26314a] dark:bg-[#070d1f]/98"
            >
                <div
                    role="separator"
                    aria-orientation="vertical"
                    aria-label={t('copilot.resize')}
                    aria-valuenow={width}
                    aria-valuemin={MIN_WIDTH}
                    tabIndex={0}
                    onPointerDown={startResize}
                    onKeyDown={onResizeKey}
                    className="absolute inset-y-0 -left-1 z-10 w-2 cursor-col-resize transition hover:bg-sync/40 focus-visible:bg-sync/60 focus-visible:outline-none"
                />
                <header className="border-b border-slate-200 px-4 py-3 dark:border-[#26314a]">
                    <div className="flex items-center justify-between gap-2">
                        <div>
                            <h2 className="text-sm font-extrabold text-slate-900 dark:text-white">
                                {t('copilot.title')}
                            </h2>
                            <p className="text-[10px] font-semibold text-slate-400">
                                {t('copilot.policyLabel')} <span className="text-sync">{aiPolicy}</span> {t('copilot.roleLabel', { role: currentRole })}
                            </p>
                        </div>
                        <div className="flex items-center gap-1.5">
                            <button
                                type="button"
                                onClick={openModelHub}
                                className="rounded-lg border border-slate-200 px-2 py-1 text-[10px] font-bold text-slate-600 dark:border-[#2b354f] dark:text-slate-200"
                            >
                                {t('copilot.modelHub')}
                            </button>
                            <button
                                type="button"
                                onClick={onClose}
                                className="flex h-8 w-8 items-center justify-center rounded-lg border border-slate-200 text-base text-slate-500 dark:border-[#2b354f]"
                                aria-label="Close copilot"
                            >
                                { '×' }
                            </button>
                        </div>
                    </div>

                    <div className="mt-2.5 flex flex-wrap items-center gap-1.5">
                        <div className="flex rounded-lg bg-slate-100 p-0.5 dark:bg-white/5">
                            <button
                                type="button"
                                onClick={() => setMode('ask')}
                                className={`rounded-md px-2.5 py-1 text-[10px] font-bold ${mode === 'ask' ? 'mode-chip' : 'text-slate-500'}`}
                            >
                                {t('copilot.ask')}
                            </button>
                            <button
                                type="button"
                                aria-label="Edit"
                                disabled={!canEditMode}
                                title={!canEditMode ? `Disabled by AI policy (${aiPolicy})` : 'Propose anchored edits'}
                                onClick={() => setMode('edit')}
                                className={`rounded-md px-2.5 py-1 text-[10px] font-bold disabled:opacity-40 ${mode === 'edit' ? 'mode-chip' : 'text-slate-500'}`}
                            >
                                {t('copilot.edit')}
                            </button>
                            <button
                                type="button"
                                aria-label="Agent"
                                disabled={!canEditMode}
                                title={!canEditMode ? `Disabled by AI policy (${aiPolicy})` : 'Plan, edit & verify in sandbox'}
                                onClick={() => setMode('agent')}
                                className={`rounded-md px-2.5 py-1 text-[10px] font-bold disabled:opacity-40 ${mode === 'agent' ? 'mode-chip' : 'text-slate-500'}`}
                            >
                                {t('copilot.agent')}
                            </button>
                        </div>
                        <div className="flex rounded-lg bg-slate-100 p-0.5 dark:bg-white/5">
                            <button
                                type="button"
                                onClick={() => setVisibility('private')}
                                className={`rounded-md px-2 py-1 text-[10px] font-bold ${visibility === 'private' ? 'mode-chip' : 'text-slate-500'}`}
                            >
                                {t('copilot.private')}
                            </button>
                            <button
                                type="button"
                                onClick={() => setVisibility('shared')}
                                className={`rounded-md px-2 py-1 text-[10px] font-bold ${visibility === 'shared' ? 'mode-chip' : 'text-slate-500'}`}
                            >
                                {t('copilot.shared')}
                            </button>
                        </div>
                        {onToggleGhost && (
                            <label className="ml-auto flex items-center gap-1 text-[10px] font-semibold text-slate-500">
                                <input
                                    type="checkbox"
                                    checked={ghostEnabled}
                                    onChange={onToggleGhost}
                                    className="accent-emerald-500"
                                />
                                {t('copilot.ghostFim')}
                            </label>
                        )}
                    </div>
                </header>

                {showModelHub && (
                    <section className="border-b border-slate-200 bg-slate-50/80 p-3 text-xs dark:border-[#26314a] dark:bg-white/[0.02] space-y-2">
                        <div className="flex items-center justify-between">
                            <strong className="text-[11px] uppercase tracking-wide text-slate-600 dark:text-slate-200">
                                {t('copilot.modelHubHeader')}
                            </strong>
                            {hubConfig?.budget && (
                                <label className="flex items-center gap-1 text-[10px] font-semibold">
                                    <input
                                        type="checkbox"
                                        checked={hubConfig.budget.localModelsOnly}
                                        onChange={async (e) => {
                                            await saveAiBudget(workspaceId, {
                                                ...hubConfig.budget,
                                                localModelsOnly: e.target.checked,
                                            });
                                            setHubConfig(await getModelHub(workspaceId));
                                            toast.success('AI data policy updated');
                                        }}
                                    />
                                    {t('copilot.localModelsOnly')}
                                </label>
                            )}
                        </div>
                        {!workspaceId ? (
                            <p className="text-[10px] text-slate-400">
                                {t('copilot.signInPrompt')}
                            </p>
                        ) : (
                            <>
                                <div className="grid grid-cols-2 gap-1.5">
                                    <select
                                        value={providerDraft.providerType}
                                        onChange={(e) =>
                                            setProviderDraft((c) => ({ ...c, providerType: e.target.value }))
                                        }
                                        className={inputClass}
                                    >
                                        <option value="ollama">{t('copilot.providerOllama')}</option>
                                        <option value="openai">{t('copilot.providerOpenAI')}</option>
                                        <option value="anthropic">{t('copilot.providerAnthropic')}</option>
                                        <option value="gemini">{t('copilot.providerGemini')}</option>
                                        <option value="groq">{t('copilot.providerGroq')}</option>
                                    </select>
                                    <input
                                        type="password"
                                        placeholder="API key (write-only)"
                                        value={providerDraft.apiKey}
                                        onChange={(e) =>
                                            setProviderDraft((c) => ({ ...c, apiKey: e.target.value }))
                                        }
                                        className={inputClass}
                                    />
                                </div>
                                <input
                                    placeholder="Base URL"
                                    value={providerDraft.baseUrl}
                                    onChange={(e) =>
                                        setProviderDraft((c) => ({ ...c, baseUrl: e.target.value }))
                                    }
                                    className={inputClass}
                                />
                                <div className="flex gap-1.5">
                                    <button
                                        type="button"
                                        onClick={async () => {
                                            const res = await testAiProvider(workspaceId, providerDraft);
                                            setTestModels(res.models || []);
                                            toast[res.ok ? 'success' : 'error'](res.message);
                                        }}
                                        className="rounded-lg border border-slate-200 px-2.5 py-1 text-[10px] font-bold dark:border-[#2b354f]"
                                    >
                                        {t('copilot.testConnection')}
                                    </button>
                                    <button
                                        type="button"
                                        onClick={async () => {
                                            try {
                                                const saved = await saveAiProvider(workspaceId, providerDraft);
                                                if (testModels[0]) {
                                                    await saveAiRoute(workspaceId, {
                                                        taskRoute: 'chat',
                                                        providerConnectionId: saved.providerConnectionId,
                                                        modelId: testModels[0],
                                                        fallbackOrder: 0,
                                                    });
                                                }
                                                setHubConfig(await getModelHub(workspaceId));
                                                setProviderDraft((c) => ({ ...c, apiKey: '' }));
                                                toast.success(`Saved (${saved.maskedKey || 'local'})`);
                                            } catch (err) {
                                                toast.error(err.message);
                                            }
                                        }}
                                        className="rounded-lg bg-sync px-2.5 py-1 text-[10px] font-extrabold text-[#062015]"
                                    >
                                        {t('copilot.saveProvider')}
                                    </button>
                                </div>
                                {hubConfig?.providers?.length > 0 && (
                                    <ul className="space-y-1 text-[10px] text-slate-500">
                                        {hubConfig.providers.map((p) => (
                                            <li key={p.providerConnectionId} className="flex justify-between">
                                                <span>{t('copilot.providerRow', { name: p.displayName, type: p.providerType })}</span>
                                                <span className="font-mono">{p.maskedKey || 'local'}</span>
                                            </li>
                                        ))}
                                    </ul>
                                )}
                            </>
                        )}
                    </section>
                )}

                <div
                    ref={scrollRef}
                    onScroll={onMessagesScroll}
                    className="min-h-0 flex-1 space-y-3 overflow-y-auto p-4"
                >
                    {latestStderr && canEditMode && (
                        <button
                            type="button"
                            onClick={runQuickFixChip}
                            disabled={busy}
                            className="w-full rounded-xl border border-violet-400/40 bg-violet-500/10 px-3 py-2 text-left text-[11px] font-bold text-violet-700 dark:text-violet-300"
                        >
                            {t('copilot.fixWithAi')}
                        </button>
                    )}

                    {lastPrePatchCode && canEdit && (
                        <button
                            type="button"
                            onClick={() => {
                                onAppliedCode?.(lastPrePatchCode, `undo-${Date.now()}`);
                                setLastPrePatchCode('');
                                toast.success('Reverted last AI patch');
                            }}
                            className="w-full rounded-lg border border-amber-400/40 bg-amber-400/10 px-2.5 py-1.5 text-[10px] font-bold text-amber-700 dark:text-amber-300"
                        >
                            {t('copilot.undoPatch')}
                        </button>
                    )}

                    {activeRun && (
                        <div className="rounded-xl border border-sky-400/35 bg-sky-500/5 p-2.5 text-[11px] space-y-1.5">
                            <div className="flex items-center justify-between gap-2">
                                <span className="font-bold text-slate-800 dark:text-slate-100">
                                    {t('copilot.agentRun', { workflow: activeRun.workflow })} <span className="text-sync">{activeRun.status}</span>
                                </span>
                                {(activeRun.status === 'queued' || activeRun.status === 'running') && (
                                    <button
                                        type="button"
                                        onClick={async () => {
                                            await cancelAgentRun(roomId, activeRun.aiRunId, { clientId, clientToken });
                                            setActiveRun((cur) => (cur ? { ...cur, status: 'cancelled' } : null));
                                            toast.success('Agent run cancelled');
                                        }}
                                        className="rounded border border-rose-400/50 px-1.5 py-0.5 text-[10px] font-bold text-rose-500"
                                    >
                                        {t('copilot.cancel')}
                                    </button>
                                )}
                            </div>
                            {activeRun.verificationSummary && (
                                <p className="text-[10px] font-semibold text-emerald-600 dark:text-sync">
                                    {activeRun.verificationSummary}
                                </p>
                            )}
                        </div>
                    )}

                    {messages.map((msg) => (
                        <article
                            key={msg.messageId}
                            className={`rounded-xl border p-3 text-xs ${
                                msg.senderRole === 'user'
                                    ? 'border-slate-200 bg-slate-50 dark:border-[#29344e] dark:bg-white/[0.03]'
                                    : 'border-emerald-500/20 bg-emerald-500/[0.04] dark:bg-emerald-500/[0.06]'
                            }`}
                        >
                            <div className="mb-1 flex items-center justify-between text-[10px] font-bold text-slate-400">
                                <span>{t('copilot.msgHeader', { author: msg.authorName, visibility: msg.visibility })}</span>
                                {msg.modelUsed && msg.modelUsed !== PARTIAL_MODEL_MARKER && (
                                    <span className="font-mono">{msg.modelUsed}</span>
                                )}
                            </div>
                            {msg.senderRole === 'user' ? (
                                <p className="whitespace-pre-wrap text-slate-800 dark:text-slate-100">{msg.content}</p>
                            ) : msg.streaming && !msg.content ? (
                                <p role="status" className="animate-pulse text-slate-500 dark:text-slate-400">
                                    {t('copilot.thinking')}
                                </p>
                            ) : (
                                <MarkdownMessage content={msg.content} />
                            )}
                            {msg.streaming && msg.content && (
                                <span
                                    aria-hidden="true"
                                    className="ml-0.5 inline-block h-3 w-1.5 animate-pulse bg-sync align-middle"
                                />
                            )}
                            {(msg.interrupted || msg.modelUsed === PARTIAL_MODEL_MARKER) && (
                                <p className="mt-1 text-[10px] font-semibold text-amber-600 dark:text-amber-400">
                                    {t('copilot.interrupted')}
                                </p>
                            )}
                            {msg.stopped && (
                                <p className="mt-1 text-[10px] font-semibold text-slate-400">{t('copilot.stopped')}</p>
                            )}
                            {msg.citations?.length > 0 && (
                                <div className="mt-2 flex flex-wrap gap-1" aria-label="Knowledge citations">
                                    {msg.citations.map((cite, idx) => (
                                        <span
                                            key={`${msg.messageId}-c-${cite.chunkId || idx}`}
                                            className="rounded-md border border-sky-400/35 bg-sky-500/10 px-1.5 py-0.5 text-[10px] font-semibold text-sky-700 dark:text-sky-300"
                                            title={cite.headingPath ? `${cite.title} — ${cite.headingPath}` : cite.title}
                                        >
                                            {t('copilot.citation', {
                                                index: idx + 1,
                                                title: cite.title,
                                                heading: cite.headingPath ? ` · ${cite.headingPath}` : '',
                                            })}
                                        </span>
                                    ))}
                                </div>
                            )}
                            {msg.proposal?.hunks?.length > 0 && (
                                <div className="mt-2 space-y-2 rounded-lg border border-slate-200 bg-white p-2 dark:border-[#29344e] dark:bg-[#080e20]">
                                    <div className="flex items-center justify-between text-[10px] font-bold">
                                        <span>
                                            {t('copilot.diffCount', {
                                                count: msg.proposal.hunks.length,
                                                unit: msg.proposal.hunks.length === 1 ? t('copilot.hunk') : t('copilot.hunks'),
                                            })}
                                        </span>
                                        {msg.proposal.stale ? (
                                            <span className="text-amber-500">{t('copilot.stale')}</span>
                                        ) : msg.proposal.status === 'applied' ? (
                                            <span className="text-sync">{t('copilot.applied')}</span>
                                        ) : (
                                            canEdit && (
                                                <button
                                                    type="button"
                                                    onClick={() => acceptProposal(msg.proposal)}
                                                    className="rounded bg-sync px-2 py-0.5 text-[10px] font-extrabold text-[#062015]"
                                                >
                                                    {t('copilot.accept')}
                                                </button>
                                            )
                                        )}
                                    </div>
                                    {msg.proposal.hunks.map((h, i) => (
                                        <div key={`${msg.messageId}-h-${i}`} className="font-mono text-[10px]">
                                            <div className="bg-rose-500/10 p-1 text-rose-700 dark:text-rose-300 whitespace-pre-wrap">
                                                {t('copilot.diffMinus', { snippet: h.originalSnippet })}
                                            </div>
                                            <div className="bg-emerald-500/10 p-1 text-emerald-700 dark:text-sync whitespace-pre-wrap">
                                                {t('copilot.diffPlus', { snippet: h.replacementSnippet })}
                                            </div>
                                        </div>
                                    ))}
                                </div>
                            )}
                        </article>
                    ))}
                </div>

                <form onSubmit={sendChat} className="border-t border-slate-200 p-3 dark:border-[#26314a] space-y-2">
                    <div className="flex flex-wrap items-center gap-1">
                        {SLASH_CHIPS.map((cmd) => (
                            <button
                                key={cmd}
                                type="button"
                                onClick={() => setPrompt((cur) => `${cmd} ${cur}`.trimStart())}
                                className="rounded bg-slate-100 px-1.5 py-0.5 text-[10px] font-mono text-slate-600 dark:bg-white/5 dark:text-slate-300"
                            >
                                {cmd}
                            </button>
                        ))}
                        <div className="ml-auto flex items-center gap-2">
                            <label className="flex items-center gap-1 text-[10px] text-slate-500">
                                <input
                                    type="checkbox"
                                    checked={useDocs}
                                    onChange={(e) => setUseDocs(e.target.checked)}
                                />
                                {t('copilot.docsFlag')}
                            </label>
                            {latestStderr && (
                                <label className="flex items-center gap-1 text-[10px] text-slate-500">
                                    <input
                                        type="checkbox"
                                        checked={includeOutput}
                                        onChange={(e) => setIncludeOutput(e.target.checked)}
                                    />
                                    {t('copilot.outputFlag')}
                                </label>
                            )}
                        </div>
                    </div>
                    <div className="flex gap-2">
                        <input
                            value={prompt}
                            onChange={(e) => setPrompt(e.target.value)}
                            placeholder={
                                mode === 'agent'
                                    ? 'Give the agent a task to plan & verify...'
                                    : mode === 'edit'
                                        ? 'Describe the edit to propose...'
                                        : 'Ask Copilot about this code...'
                            }
                            className={inputClass}
                        />
                        {streaming ? (
                            <button
                                type="button"
                                onClick={() => streamAbortRef.current?.abort()}
                                className="rounded-lg border border-rose-400/60 px-3 py-1.5 text-xs font-extrabold text-rose-500 transition hover:bg-rose-500/10"
                            >
                                {t('copilot.stop')}
                            </button>
                        ) : (
                            <button
                                type="submit"
                                disabled={busy || !prompt.trim()}
                                className="rounded-lg bg-sync px-3 py-1.5 text-xs font-extrabold text-[#062015] disabled:opacity-45"
                            >
                                {busy ? '...' : t('copilot.send')}
                            </button>
                        )}
                    </div>
                </form>
            </aside>
        </>
    );
};

export default CopilotDrawer;

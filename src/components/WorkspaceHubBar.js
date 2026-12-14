import React, { useEffect, useState } from 'react';
import toast from 'react-hot-toast';
import AdminDashboardPanel from './AdminDashboardPanel';
import { t } from '../i18n/messages';
import {
    createProblem,
    deleteKnowledgeDoc,
    devSignIn,
    getAuthState,
    indexWorkspaceProblems,
    ingestKnowledgeDoc,
    launchProblemRoom,
    listKnowledgeDocs,
    listProblems,
    searchKnowledge,
    signOut,
    uploadKnowledgeFile,
    verifyTotpChallenge,
} from '../utils/productApi';

const inputClass =
    'w-full rounded-lg border border-slate-200 bg-white px-2.5 py-1.5 text-xs text-slate-800 outline-none focus:border-sync dark:border-[#2d3652] dark:bg-[#0a1024] dark:text-slate-100';

const WorkspaceHubBar = ({ onLaunchRoom }) => {
    const [auth, setAuth] = useState(null);
    const [open, setOpen] = useState(false);
    const [selectedWorkspaceId, setSelectedWorkspaceId] = useState('');
    const [hubTab, setHubTab] = useState('problems');
    const [problems, setProblems] = useState([]);
    const [knowledgeDocs, setKnowledgeDocs] = useState([]);
    const [knowledgeDraft, setKnowledgeDraft] = useState({
        title: '',
        visibility: 'all',
        content: '',
    });
    const [knowledgeSearchQuery, setKnowledgeSearchQuery] = useState('');
    const [knowledgeHits, setKnowledgeHits] = useState([]);
    const [loginDraft, setLoginDraft] = useState({ email: '', displayName: '' });
    const [mfaCode, setMfaCode] = useState('');
    const [newProblem, setNewProblem] = useState({
        title: '',
        mode: 'interview',
        defaultLanguage: 'python',
        difficulty: 'medium',
        starterCode: 'def solve(x):\n    return x\n',
        visibleLabel: 'Sample case',
        visibleExpected: '42',
        hiddenLabel: 'Hidden edge case',
        hiddenExpected: '99',
    });

    useEffect(() => {
        let cancelled = false;
        getAuthState()
            .then((data) => {
                if (cancelled) return;
                setAuth(data);
                if (data?.workspaces?.length) {
                    setSelectedWorkspaceId(data.workspaces[0].workspaceId);
                }
            })
            .catch(() => undefined);
        return () => {
            cancelled = true;
        };
    }, []);

    useEffect(() => {
        if (!open || !auth?.authenticated || !selectedWorkspaceId) return;
        listProblems(selectedWorkspaceId)
            .then((data) => setProblems(data.problems || []))
            .catch(() => undefined);
        listKnowledgeDocs(selectedWorkspaceId)
            .then((data) => setKnowledgeDocs(data.documents || []))
            .catch(() => undefined);
    }, [open, auth?.authenticated, selectedWorkspaceId]);

    if (!auth) return null;

    const handleDevLogin = async (event) => {
        event.preventDefault();
        try {
            const data = await devSignIn(loginDraft);
            setAuth(data);
            if (data.mfaRequired) {
                toast(t('auth.mfaTitle'));
                return;
            }
            if (data.workspaces?.length) {
                setSelectedWorkspaceId(data.workspaces[0].workspaceId);
            }
            toast.success(`Signed in as ${data.user.displayName}`);
        } catch (error) {
            toast.error(error.message);
        }
    };

    const handleTotpChallenge = async (event) => {
        event.preventDefault();
        if (!mfaCode.trim()) return;
        try {
            await verifyTotpChallenge(mfaCode.trim());
            const refreshed = await getAuthState();
            setAuth(refreshed);
            setMfaCode('');
            if (refreshed.workspaces?.length) {
                setSelectedWorkspaceId(refreshed.workspaces[0].workspaceId);
            }
            toast.success(t('auth.mfaPassed'));
        } catch (error) {
            toast.error(error.message);
        }
    };

    const handleCreateProblem = async (event) => {
        event.preventDefault();
        if (!selectedWorkspaceId || !newProblem.title.trim()) return;
        try {
            await createProblem(selectedWorkspaceId, {
                title: newProblem.title.trim(),
                mode: newProblem.mode,
                defaultLanguage: newProblem.defaultLanguage,
                difficulty: newProblem.difficulty,
                starterCode: newProblem.starterCode,
                tests: [
                    newProblem.visibleLabel.trim()
                        ? {
                              label: newProblem.visibleLabel.trim(),
                              stdin: '',
                              expectedOutput: newProblem.visibleExpected,
                              isHidden: false,
                          }
                        : null,
                    newProblem.hiddenLabel.trim()
                        ? {
                              label: newProblem.hiddenLabel.trim(),
                              stdin: '',
                              expectedOutput: newProblem.hiddenExpected,
                              isHidden: true,
                          }
                        : null,
                ].filter(Boolean),
            });
            const refreshed = await listProblems(selectedWorkspaceId);
            setProblems(refreshed.problems || []);
            setNewProblem((cur) => ({ ...cur, title: '' }));
            toast.success('Problem saved to workspace library');
        } catch (error) {
            toast.error(error.message);
        }
    };

    const handleLaunch = async (problemId) => {
        try {
            const room = await launchProblemRoom(selectedWorkspaceId, problemId, {
                hostName: auth.user?.displayName || 'Host',
            });
            onLaunchRoom(room);
        } catch (error) {
            toast.error(error.message);
        }
    };

    const refreshKnowledge = async () => {
        if (!selectedWorkspaceId) return;
        const data = await listKnowledgeDocs(selectedWorkspaceId);
        setKnowledgeDocs(data.documents || []);
    };

    const handleIngestKnowledge = async (event) => {
        event.preventDefault();
        if (!selectedWorkspaceId || !knowledgeDraft.title.trim() || !knowledgeDraft.content.trim()) return;
        try {
            const res = await ingestKnowledgeDoc(selectedWorkspaceId, {
                title: knowledgeDraft.title.trim(),
                visibility: knowledgeDraft.visibility,
                content: knowledgeDraft.content,
                sourceType: 'docs',
            });
            await refreshKnowledge();
            setKnowledgeDraft({ title: '', visibility: 'all', content: '' });
            toast.success(`Indexed ${res.chunkCount} chunk(s)`);
        } catch (error) {
            toast.error(error.message);
        }
    };

    const handleUploadKnowledge = async (event) => {
        const file = event.target.files?.[0];
        if (!file || !selectedWorkspaceId) return;
        try {
            const res = await uploadKnowledgeFile(selectedWorkspaceId, file, file.name, knowledgeDraft.visibility);
            await refreshKnowledge();
            toast.success(`Uploaded ${file.name} (${res.chunkCount} chunks)`);
        } catch (error) {
            toast.error(error.message);
        } finally {
            event.target.value = '';
        }
    };

    const handleIndexProblems = async () => {
        if (!selectedWorkspaceId) return;
        try {
            const res = await indexWorkspaceProblems(selectedWorkspaceId);
            await refreshKnowledge();
            toast.success(`Indexed ${res.indexedCount} problem(s) (hidden tests excluded)`);
        } catch (error) {
            toast.error(error.message);
        }
    };

    const handleKnowledgeSearch = async (event) => {
        event.preventDefault();
        if (!selectedWorkspaceId || !knowledgeSearchQuery.trim()) return;
        try {
            const res = await searchKnowledge(selectedWorkspaceId, {
                query: knowledgeSearchQuery.trim(),
                topK: 4,
            });
            setKnowledgeHits(res.hits || []);
        } catch (error) {
            toast.error(error.message);
        }
    };

    const activeWorkspace = auth.workspaces?.find(
        (ws) => ws.workspaceId === selectedWorkspaceId
    );

    return (
        <div className="fixed left-4 top-4 z-50 sm:left-6 sm:top-6">
            <button
                type="button"
                onClick={() => setOpen((cur) => !cur)}
                className="inline-flex items-center gap-2 rounded-full border border-slate-200 bg-white/95 px-3.5 py-2 text-xs font-bold text-slate-700 shadow-lg backdrop-blur transition hover:border-sync/60 dark:border-[#2a3450] dark:bg-[#0d1228]/95 dark:text-slate-100"
            >
                <span className="h-2 w-2 rounded-full bg-sync" />
                {auth.authenticated
                    ? `${auth.user?.displayName} · Problem Library`
                    : 'Host Sign In & Library'}
            </button>

            {open && (
                <section className="mt-2 w-[360px] max-w-[calc(100vw-2rem)] max-h-[80vh] overflow-y-auto rounded-2xl border border-slate-200 bg-white p-4 shadow-2xl dark:border-[#29344e] dark:bg-[#0b1024]">
                    {!auth.authenticated ? (
                        <div className="space-y-3">
                            {auth.mfaRequired ? (
                                <form onSubmit={handleTotpChallenge} className="space-y-2">
                                    <p className="text-xs font-bold text-slate-700 dark:text-slate-200">
                                        {t('auth.mfaTitle')}
                                    </p>
                                    <input
                                        type="text"
                                        required
                                        placeholder={t('auth.mfaPlaceholder')}
                                        value={mfaCode}
                                        onChange={(e) => setMfaCode(e.target.value)}
                                        className={inputClass}
                                    />
                                    <button
                                        type="submit"
                                        className="w-full rounded-lg bg-sync px-3 py-2 text-xs font-extrabold text-[#062015]"
                                    >
                                        {t('auth.mfaSubmit')}
                                    </button>
                                </form>
                            ) : (
                                <>
                            <div className="flex items-center justify-between">
                                <h2 className="text-sm font-extrabold text-slate-900 dark:text-white">
                                    {t('hub.signInTitle')}
                                </h2>
                                <button
                                    type="button"
                                    onClick={() => setOpen(false)}
                                    className="text-sm text-slate-400"
                                >
                                    ×
                                </button>
                            </div>
                            {auth.oidcConfigured && (
                                <a
                                    href="/api/auth/login/oidc?returnUrl=/"
                                    className="block w-full rounded-lg bg-sync px-3 py-2 text-center text-xs font-extrabold text-[#062015]"
                                >
                                    {t('hub.continueOidc')}
                                </a>
                            )}
                            {auth.devAuthEnabled && (
                                <form onSubmit={handleDevLogin} className="space-y-2">
                                    <input
                                        type="email"
                                        required
                                        placeholder="host@company.com"
                                        value={loginDraft.email}
                                        onChange={(e) =>
                                            setLoginDraft((c) => ({ ...c, email: e.target.value }))
                                        }
                                        className={inputClass}
                                    />
                                    <input
                                        type="text"
                                        placeholder="Display name"
                                        value={loginDraft.displayName}
                                        onChange={(e) =>
                                            setLoginDraft((c) => ({
                                                ...c,
                                                displayName: e.target.value,
                                            }))
                                        }
                                        className={inputClass}
                                    />
                                    <button
                                        type="submit"
                                        className="w-full rounded-lg bg-sync px-3 py-2 text-xs font-extrabold text-[#062015]"
                                    >
                                        {t('hub.signInLocalDev')}
                                    </button>
                                </form>
                            )}
                                </>
                            )}
                        </div>
                    ) : (
                        <div className="space-y-4">
                            <div className="flex items-center justify-between gap-2">
                                <div>
                                    <p className="text-xs font-extrabold text-slate-900 dark:text-white">
                                        {activeWorkspace?.name || t('hub.workspaceDefault')}
                                    </p>
                                    <p className="text-[10px] uppercase tracking-wide text-sync font-bold">
                                        {t('hub.planRoleLine', {
                                            plan: activeWorkspace?.plan || 'free',
                                            role: activeWorkspace?.role || 'owner',
                                        })}
                                    </p>
                                </div>
                                <button
                                    type="button"
                                    onClick={async () => {
                                        await signOut();
                                        setAuth({ ...auth, authenticated: false, workspaces: [] });
                                        setProblems([]);
                                    }}
                                    className="rounded-lg border border-slate-200 px-2 py-1 text-[10px] font-bold text-slate-500 dark:border-[#2a3450]"
                                >
                                    {t('hub.signOut')}
                                </button>
                            </div>

                            {auth.workspaces.length > 1 && (
                                <select
                                    value={selectedWorkspaceId}
                                    onChange={(e) => setSelectedWorkspaceId(e.target.value)}
                                    className={inputClass}
                                >
                                    {auth.workspaces.map((ws) => (
                                        <option key={ws.workspaceId} value={ws.workspaceId}>
                                            {ws.name} ({ws.plan})
                                        </option>
                                    ))}
                                </select>
                            )}

                            <div className="flex rounded-lg bg-slate-100 p-0.5 dark:bg-white/5">
                                <button
                                    type="button"
                                    onClick={() => setHubTab('problems')}
                                    className={`flex-1 rounded-md px-2 py-1 text-[11px] font-bold ${
                                        hubTab === 'problems' ? 'mode-chip' : 'text-slate-500'
                                    }`}
                                >
                                    {t('hub.tabProblems', { count: problems.length })}
                                </button>
                                <button
                                    type="button"
                                    onClick={() => setHubTab('knowledge')}
                                    className={`flex-1 rounded-md px-2 py-1 text-[11px] font-bold ${
                                        hubTab === 'knowledge' ? 'mode-chip' : 'text-slate-500'
                                    }`}
                                >
                                    {t('hub.tabKnowledge', { count: knowledgeDocs.length })}
                                </button>
                                <button
                                    type="button"
                                    onClick={() => setHubTab('admin')}
                                    className={`flex-1 rounded-md px-2 py-1 text-[11px] font-bold ${
                                        hubTab === 'admin' ? 'mode-chip' : 'text-slate-500'
                                    }`}
                                >
                                    {t('hub.tabAdmin')}
                                </button>
                            </div>

                            {hubTab === 'problems' ? (
                            <>
                            <div className="space-y-2">
                                <h3 className="text-[11px] font-bold uppercase tracking-wide text-slate-500">
                                    {t('hub.problemLibrary', { count: problems.length })}
                                </h3>
                                {problems.map((p) => (
                                    <div
                                        key={p.problemId}
                                        className="flex items-center justify-between gap-2 rounded-xl border border-slate-200 p-2.5 dark:border-[#2a3450]"
                                    >
                                        <div className="min-w-0">
                                            <p className="truncate text-xs font-bold text-slate-800 dark:text-white">
                                                {p.title}
                                            </p>
                                            <p className="text-[10px] text-slate-400">
                                                {t('hub.problemMeta', {
                                                    mode: p.mode,
                                                    language: p.defaultLanguage,
                                                    visible: p.visibleTestCount,
                                                    hidden: p.hiddenTestCount,
                                                })}
                                            </p>
                                        </div>
                                        <button
                                            type="button"
                                            onClick={() => handleLaunch(p.problemId)}
                                            className="shrink-0 rounded-lg bg-sync px-2.5 py-1.5 text-[10px] font-extrabold text-[#062015]"
                                        >
                                            {t('hub.startRoom')}
                                        </button>
                                    </div>
                                ))}
                            </div>

                            <form onSubmit={handleCreateProblem} className="space-y-2 border-t border-slate-200 pt-3 dark:border-[#2a3450]">
                                <h3 className="text-[11px] font-bold uppercase tracking-wide text-slate-500">
                                    {t('hub.newProblemTemplate')}
                                </h3>
                                <input
                                    required
                                    placeholder="Problem title (e.g. LRU Cache)"
                                    value={newProblem.title}
                                    onChange={(e) =>
                                        setNewProblem((c) => ({ ...c, title: e.target.value }))
                                    }
                                    className={inputClass}
                                />
                                <div className="grid grid-cols-2 gap-2">
                                    <select
                                        value={newProblem.mode}
                                        onChange={(e) =>
                                            setNewProblem((c) => ({ ...c, mode: e.target.value }))
                                        }
                                        className={inputClass}
                                    >
                                        <option value="interview">{t('hub.modeInterview')}</option>
                                        <option value="training">{t('hub.modeTraining')}</option>
                                        <option value="debugging">{t('hub.modeDebugging')}</option>
                                    </select>
                                    <select
                                        value={newProblem.defaultLanguage}
                                        onChange={(e) =>
                                            setNewProblem((c) => ({
                                                ...c,
                                                defaultLanguage: e.target.value,
                                            }))
                                        }
                                        className={inputClass}
                                    >
                                        <option value="python">{t('hub.langPython')}</option>
                                        <option value="javascript">{t('hub.langJavaScript')}</option>
                                        <option value="csharp">{t('hub.langCSharp')}</option>
                                        <option value="cpp">{t('hub.langCpp')}</option>
                                    </select>
                                </div>
                                <textarea
                                    rows={3}
                                    value={newProblem.starterCode}
                                    onChange={(e) =>
                                        setNewProblem((c) => ({ ...c, starterCode: e.target.value }))
                                    }
                                    className={`${inputClass} font-mono`}
                                />
                                <button
                                    type="submit"
                                    className="w-full rounded-lg border border-sync/50 py-1.5 text-xs font-bold text-sync hover:bg-sync/10"
                                >
                                    {t('hub.saveProblem')}
                                </button>
                            </form>
                            </>
                            ) : hubTab === 'knowledge' ? (
                            <div className="space-y-3">
                                <div className="flex items-center justify-between gap-2">
                                    <h3 className="text-[11px] font-bold uppercase tracking-wide text-slate-500">
                                        {t('hub.knowledgeBaseTitle')}
                                    </h3>
                                    <button
                                        type="button"
                                        onClick={handleIndexProblems}
                                        className="rounded-lg border border-sync/50 px-2 py-1 text-[10px] font-bold text-sync hover:bg-sync/10"
                                    >
                                        {t('hub.indexProblems')}
                                    </button>
                                </div>

                                <form onSubmit={handleKnowledgeSearch} className="flex gap-1.5">
                                    <input
                                        placeholder="Search workspace docs..."
                                        value={knowledgeSearchQuery}
                                        onChange={(e) => setKnowledgeSearchQuery(e.target.value)}
                                        className={inputClass}
                                    />
                                    <button
                                        type="submit"
                                        className="shrink-0 rounded-lg bg-slate-800 px-2.5 py-1 text-[10px] font-bold text-white dark:bg-white/15"
                                    >
                                        {t('hub.search')}
                                    </button>
                                </form>

                                {knowledgeHits.length > 0 && (
                                    <div className="space-y-1.5 rounded-xl border border-sky-400/30 bg-sky-500/5 p-2">
                                        {knowledgeHits.map((h) => (
                                            <div key={h.chunkId} className="text-[10px]">
                                                <p className="font-bold text-slate-800 dark:text-slate-100">
                                                    {h.title} {h.headingPath ? `· ${h.headingPath}` : ''}
                                                </p>
                                                <p className="line-clamp-2 text-slate-500">{h.content}</p>
                                            </div>
                                        ))}
                                    </div>
                                )}

                                <div className="space-y-1.5 max-h-40 overflow-y-auto">
                                    {knowledgeDocs.map((doc) => (
                                        <div
                                            key={doc.documentId}
                                            className="flex items-center justify-between gap-2 rounded-xl border border-slate-200 p-2 dark:border-[#2a3450]"
                                        >
                                            <div className="min-w-0">
                                                <p className="truncate text-xs font-bold text-slate-800 dark:text-white">
                                                    {doc.title}
                                                </p>
                                                <p className="text-[10px] text-slate-400">
                                                    {t('hub.knowledgeMeta', {
                                                        sourceType: doc.sourceType,
                                                        visibility: doc.visibility,
                                                        count: doc.chunkCount,
                                                    })}
                                                </p>
                                            </div>
                                            {doc.scope !== 'global' && (
                                                <button
                                                    type="button"
                                                    onClick={async () => {
                                                        await deleteKnowledgeDoc(selectedWorkspaceId, doc.documentId);
                                                        await refreshKnowledge();
                                                        toast.success('Removed from knowledge base');
                                                    }}
                                                    className="shrink-0 rounded border border-rose-400/40 px-1.5 py-0.5 text-[10px] font-bold text-rose-500"
                                                >
                                                    {t('hub.delete')}
                                                </button>
                                            )}
                                        </div>
                                    ))}
                                </div>

                                <form onSubmit={handleIngestKnowledge} className="space-y-2 border-t border-slate-200 pt-2 dark:border-[#2a3450]">
                                    <div className="flex gap-2">
                                        <input
                                            required
                                            placeholder="Doc / Rubric title"
                                            value={knowledgeDraft.title}
                                            onChange={(e) =>
                                                setKnowledgeDraft((c) => ({ ...c, title: e.target.value }))
                                            }
                                            className={inputClass}
                                        />
                                        <select
                                            value={knowledgeDraft.visibility}
                                            onChange={(e) =>
                                                setKnowledgeDraft((c) => ({ ...c, visibility: e.target.value }))
                                            }
                                            className="rounded-lg border border-slate-200 bg-white px-2 py-1 text-[10px] dark:border-[#2d3652] dark:bg-[#0a1024]"
                                        >
                                            <option value="all">{t('hub.visibilityEveryone')}</option>
                                            <option value="host-only">{t('hub.visibilityHostOnly')}</option>
                                        </select>
                                    </div>
                                    <textarea
                                        rows={3}
                                        required
                                        placeholder="Markdown docs, rubric notes, or incident guide..."
                                        value={knowledgeDraft.content}
                                        onChange={(e) =>
                                            setKnowledgeDraft((c) => ({ ...c, content: e.target.value }))
                                        }
                                        className={inputClass}
                                    />
                                    <div className="flex items-center justify-between gap-2">
                                        <label className="cursor-pointer rounded-lg border border-slate-300 px-2 py-1 text-[10px] font-bold text-slate-600 dark:border-[#2d3652] dark:text-slate-300">
                                            {t('hub.uploadKnowledge')}
                                            <input
                                                type="file"
                                                accept=".md,.txt,.cs,.js,.py,.java,.go,.ts,.json,.yaml,.yml"
                                                onChange={handleUploadKnowledge}
                                                className="hidden"
                                            />
                                        </label>
                                        <button
                                            type="submit"
                                            className="rounded-lg bg-sync px-3 py-1 text-[10px] font-extrabold text-[#062015]"
                                        >
                                            {t('hub.addKnowledgeDoc')}
                                        </button>
                                    </div>
                                </form>
                            </div>
                            ) : (
                            <AdminDashboardPanel workspaceId={selectedWorkspaceId} />
                            )}
                        </div>
                    )}
                </section>
            )}
        </div>
    );
};

export default WorkspaceHubBar;

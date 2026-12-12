import React, { useEffect, useState } from 'react';
import toast from 'react-hot-toast';
import {
    createProblem,
    devSignIn,
    getAuthState,
    launchProblemRoom,
    listProblems,
    signOut,
} from '../utils/productApi';

const inputClass =
    'w-full rounded-lg border border-slate-200 bg-white px-2.5 py-1.5 text-xs text-slate-800 outline-none focus:border-sync dark:border-[#2d3652] dark:bg-[#0a1024] dark:text-slate-100';

const WorkspaceHubBar = ({ onLaunchRoom }) => {
    const [auth, setAuth] = useState(null);
    const [open, setOpen] = useState(false);
    const [selectedWorkspaceId, setSelectedWorkspaceId] = useState('');
    const [problems, setProblems] = useState([]);
    const [loginDraft, setLoginDraft] = useState({ email: '', displayName: '' });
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
    }, [open, auth?.authenticated, selectedWorkspaceId]);

    if (!auth) return null;

    const handleDevLogin = async (event) => {
        event.preventDefault();
        try {
            const data = await devSignIn(loginDraft);
            setAuth(data);
            if (data.workspaces?.length) {
                setSelectedWorkspaceId(data.workspaces[0].workspaceId);
            }
            toast.success(`Signed in as ${data.user.displayName}`);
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
                            <div className="flex items-center justify-between">
                                <h2 className="text-sm font-extrabold text-slate-900 dark:text-white">
                                    Sign in to Workspace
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
                                    Continue with SSO (OIDC)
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
                                        Sign in (Local Dev)
                                    </button>
                                </form>
                            )}
                        </div>
                    ) : (
                        <div className="space-y-4">
                            <div className="flex items-center justify-between gap-2">
                                <div>
                                    <p className="text-xs font-extrabold text-slate-900 dark:text-white">
                                        {activeWorkspace?.name || 'Workspace'}
                                    </p>
                                    <p className="text-[10px] uppercase tracking-wide text-sync font-bold">
                                        {activeWorkspace?.plan || 'free'} plan ·{' '}
                                        {activeWorkspace?.role || 'owner'}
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
                                    Sign out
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

                            <div className="space-y-2">
                                <h3 className="text-[11px] font-bold uppercase tracking-wide text-slate-500">
                                    Problem Library ({problems.length})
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
                                                {p.mode} · {p.defaultLanguage} · {p.visibleTestCount} visible /{' '}
                                                {p.hiddenTestCount} hidden
                                            </p>
                                        </div>
                                        <button
                                            type="button"
                                            onClick={() => handleLaunch(p.problemId)}
                                            className="shrink-0 rounded-lg bg-sync px-2.5 py-1.5 text-[10px] font-extrabold text-[#062015]"
                                        >
                                            Start Room
                                        </button>
                                    </div>
                                ))}
                            </div>

                            <form onSubmit={handleCreateProblem} className="space-y-2 border-t border-slate-200 pt-3 dark:border-[#2a3450]">
                                <h3 className="text-[11px] font-bold uppercase tracking-wide text-slate-500">
                                    New Problem Template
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
                                        <option value="interview">Interview</option>
                                        <option value="training">Training</option>
                                        <option value="debugging">Debugging</option>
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
                                        <option value="python">Python</option>
                                        <option value="javascript">JavaScript</option>
                                        <option value="csharp">C#</option>
                                        <option value="cpp">C++</option>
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
                                    Save Problem
                                </button>
                            </form>
                        </div>
                    )}
                </section>
            )}
        </div>
    );
};

export default WorkspaceHubBar;

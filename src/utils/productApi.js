const parseJson = async (response) => {
    const data = await response.json().catch(() => ({}));
    if (!response.ok) {
        throw new Error(data.message || `Request failed (${response.status})`);
    }
    return data;
};

export const getAuthState = async () => {
    const response = await fetch('/api/auth/me', { credentials: 'same-origin' });
    if (!response.ok) {
        return { authenticated: false, oidcConfigured: false, devAuthEnabled: false, workspaces: [] };
    }
    return response.json().catch(() => ({ authenticated: false, workspaces: [] }));
};

export const devSignIn = async ({ email, displayName }) =>
    parseJson(
        await fetch('/api/auth/dev-login', {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify({ email, displayName }),
        })
    );

export const signOut = async () =>
    parseJson(
        await fetch('/api/auth/logout', {
            method: 'POST',
            credentials: 'same-origin',
        })
    );

export const listProblems = async (workspaceId) =>
    parseJson(
        await fetch(`/api/problems?workspaceId=${encodeURIComponent(workspaceId)}`, {
            credentials: 'same-origin',
        })
    );

export const createProblem = async (workspaceId, problem) =>
    parseJson(
        await fetch(`/api/problems?workspaceId=${encodeURIComponent(workspaceId)}`, {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(problem),
        })
    );

export const launchProblemRoom = async (workspaceId, problemId, payload = {}) =>
    parseJson(
        await fetch(
            `/api/problems/${encodeURIComponent(problemId)}/launch-room?workspaceId=${encodeURIComponent(workspaceId)}`,
            {
                method: 'POST',
                credentials: 'same-origin',
                headers: { 'content-type': 'application/json' },
                body: JSON.stringify(payload),
            }
        )
    );

export const getScorecard = async (roomId, hostKey = '') =>
    parseJson(
        await fetch(`/api/rooms/${encodeURIComponent(roomId)}/scorecard`, {
            credentials: 'same-origin',
            headers: hostKey ? { 'x-syncdev-host-key': hostKey } : {},
        })
    );

export const saveScorecard = async (roomId, payload) =>
    parseJson(
        await fetch(`/api/rooms/${encodeURIComponent(roomId)}/scorecard`, {
            method: 'PUT',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(payload),
        })
    );

export const createReportShare = async (roomId, { hostKey = '', ttlHours = 72 } = {}) =>
    parseJson(
        await fetch(`/api/rooms/${encodeURIComponent(roomId)}/report-share`, {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify({ hostKey, ttlHours }),
        })
    );

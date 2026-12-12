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

export const listCopilotMessages = async (roomId, { clientId, clientToken }) =>
    parseJson(
        await fetch(
            `/api/rooms/${encodeURIComponent(roomId)}/copilot/messages?clientId=${encodeURIComponent(clientId)}&clientToken=${encodeURIComponent(clientToken)}`,
            { credentials: 'same-origin' }
        )
    );

export const chatCopilot = async (roomId, payload) =>
    parseJson(
        await fetch(`/api/rooms/${encodeURIComponent(roomId)}/copilot/chat`, {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(payload),
        })
    );

export const assistCode = async (roomId, payload) =>
    parseJson(
        await fetch(`/api/rooms/${encodeURIComponent(roomId)}/copilot/assist`, {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(payload),
        })
    );

export const applyAiProposal = async (roomId, payload) =>
    parseJson(
        await fetch(`/api/rooms/${encodeURIComponent(roomId)}/copilot/apply`, {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(payload),
        })
    );

export const getModelHub = async (workspaceId) =>
    parseJson(
        await fetch(`/api/workspaces/${encodeURIComponent(workspaceId)}/ai`, {
            credentials: 'same-origin',
        })
    );

export const saveAiProvider = async (workspaceId, payload) =>
    parseJson(
        await fetch(`/api/workspaces/${encodeURIComponent(workspaceId)}/ai/providers`, {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(payload),
        })
    );

export const testAiProvider = async (workspaceId, payload) =>
    parseJson(
        await fetch(`/api/workspaces/${encodeURIComponent(workspaceId)}/ai/providers/test`, {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(payload),
        })
    );

export const saveAiRoute = async (workspaceId, payload) =>
    parseJson(
        await fetch(`/api/workspaces/${encodeURIComponent(workspaceId)}/ai/routes`, {
            method: 'PUT',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(payload),
        })
    );

export const saveAiBudget = async (workspaceId, payload) =>
    parseJson(
        await fetch(`/api/workspaces/${encodeURIComponent(workspaceId)}/ai/budget`, {
            method: 'PUT',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(payload),
        })
    );

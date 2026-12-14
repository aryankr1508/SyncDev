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

export const verifyTotpChallenge = async (code) =>
    parseJson(
        await fetch('/api/auth/totp/challenge', {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify({ code }),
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

export const listKnowledgeDocs = async (workspaceId) =>
    parseJson(
        await fetch(`/api/workspaces/${encodeURIComponent(workspaceId)}/knowledge`, {
            credentials: 'same-origin',
        })
    );

export const ingestKnowledgeDoc = async (workspaceId, payload) =>
    parseJson(
        await fetch(`/api/workspaces/${encodeURIComponent(workspaceId)}/knowledge`, {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(payload),
        })
    );

export const uploadKnowledgeFile = async (workspaceId, file, title = '', visibility = 'all') => {
    const formData = new FormData();
    formData.append('file', file);
    if (title) formData.append('title', title);
    formData.append('visibility', visibility);
    return parseJson(
        await fetch(`/api/workspaces/${encodeURIComponent(workspaceId)}/knowledge/upload`, {
            method: 'POST',
            credentials: 'same-origin',
            body: formData,
        })
    );
};

export const indexWorkspaceProblems = async (workspaceId) =>
    parseJson(
        await fetch(`/api/workspaces/${encodeURIComponent(workspaceId)}/knowledge/index-problems`, {
            method: 'POST',
            credentials: 'same-origin',
        })
    );

export const searchKnowledge = async (workspaceId, payload) =>
    parseJson(
        await fetch(`/api/workspaces/${encodeURIComponent(workspaceId)}/knowledge/search`, {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(payload),
        })
    );

export const deleteKnowledgeDoc = async (workspaceId, documentId) => {
    const res = await fetch(
        `/api/workspaces/${encodeURIComponent(workspaceId)}/knowledge/${encodeURIComponent(documentId)}`,
        {
            method: 'DELETE',
            credentials: 'same-origin',
        }
    );
    if (!res.ok) {
        await parseJson(res);
    }
};

export const startAgentRun = async (roomId, payload) =>
    parseJson(
        await fetch(`/api/rooms/${encodeURIComponent(roomId)}/copilot/runs`, {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(payload),
        })
    );

export const getAgentRun = async (roomId, runId, { clientId, clientToken }) => {
    const params = new URLSearchParams({ clientId, clientToken });
    return parseJson(
        await fetch(
            `/api/rooms/${encodeURIComponent(roomId)}/copilot/runs/${encodeURIComponent(runId)}?${params}`,
            { credentials: 'same-origin' }
        )
    );
};

export const cancelAgentRun = async (roomId, runId, payload) =>
    parseJson(
        await fetch(`/api/rooms/${encodeURIComponent(roomId)}/copilot/runs/${encodeURIComponent(runId)}/cancel`, {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(payload),
        })
    );

export const verifyAiProposal = async (roomId, payload) =>
    parseJson(
        await fetch(`/api/rooms/${encodeURIComponent(roomId)}/copilot/verify`, {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(payload),
        })
    );

const postRoomSyncAction = async (payload) =>
    parseJson(
        await fetch('/api/room-sync', {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(payload),
        })
    );

export const listRoomFiles = async (roomId) =>
    postRoomSyncAction({ action: 'list-files', roomId });

export const getRoomFile = async (roomId, path) =>
    postRoomSyncAction({ action: 'get-file', roomId, path });

export const saveRoomFile = async ({ roomId, clientId, clientToken, path, fileContent, language }) =>
    postRoomSyncAction({
        action: 'save-file',
        roomId,
        clientId,
        clientToken,
        path,
        fileContent,
        language,
    });

export const deleteRoomFile = async ({ roomId, clientId, clientToken, path }) =>
    postRoomSyncAction({
        action: 'delete-file',
        roomId,
        clientId,
        clientToken,
        path,
    });

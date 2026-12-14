import React from 'react';
import { render, screen, waitFor } from '@testing-library/react';
import { vi } from 'vitest';
import AdminDashboardPanel from './AdminDashboardPanel';

test('renders tenant-scoped admin metrics and cost from overview API', async () => {
    const fetchMock = vi.fn().mockResolvedValue({
        ok: true,
        json: async () => ({
            workspaceId: 'ws-1',
            plan: 'team',
            outboxPendingCount: 0,
            meters: [{ aiRunCount: 7, executionCount: 19 }],
            estimatedCostUsd: { total: 0.0159 },
        }),
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<AdminDashboardPanel workspaceId="ws-1" />);

    await waitFor(() => {
        expect(screen.getByText('team')).toBeInTheDocument();
        expect(screen.getByText('7')).toBeInTheDocument();
        expect(screen.getByText('19')).toBeInTheDocument();
        expect(screen.getByText('$0.0159')).toBeInTheDocument();
    });

    vi.unstubAllGlobals();
});

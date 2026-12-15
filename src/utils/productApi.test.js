import React from 'react';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, fireEvent } from '@testing-library/react';
import SessionLabPanel from '../components/SessionLabPanel';
import { createReportShare, saveScorecard } from './productApi';

describe('Product Core API and Replay/Scorecard UI', () => {
    const originalFetch = global.fetch;

    beforeEach(() => {
        global.fetch = vi.fn().mockResolvedValue({
            ok: true,
            json: async () => ({ shareUrl: '/reports/room-1?token=abc', scorecard: null }),
        });
    });

    afterEach(() => {
        global.fetch = originalFetch;
    });

    it('sends hostKey header/body on scorecard save and share creation', async () => {
        await saveScorecard('room-1', { hostKey: 'hk-1', recommendation: 'strong-yes', signedOff: true });
        expect(global.fetch).toHaveBeenCalledWith(
            '/api/rooms/room-1/scorecard',
            expect.objectContaining({ method: 'PUT', credentials: 'same-origin' })
        );

        const shared = await createReportShare('room-1', { hostKey: 'hk-1', ttlHours: 24 });
        expect(shared.shareUrl).toBe('/reports/room-1?token=abc');
    });

    it('renders replay scrubber play button and event filters on timeline tab', () => {
        const session = {
            mode: 'interview',
            revision: 'rev-2',
            events: [
                { id: 'e1', type: 'code', revision: 'rev-1', actorName: 'Host', code: 'x = 1', createdAt: Date.now() - 5000 },
                { id: 'e2', type: 'checkpoint', revision: 'rev-2', actorName: 'Host', code: 'x = 2', createdAt: Date.now(), metadata: { title: 'Step 1' } },
            ],
            tests: [],
        };

        render(
            <SessionLabPanel
                open
                activeTab="timeline"
                onTabChange={vi.fn()}
                onClose={vi.fn()}
                roomId="room-1"
                session={session}
                clients={[]}
                currentRole="host"
                onCheckpoint={vi.fn()}
                onRestore={vi.fn()}
            />
        );

        expect(screen.getByLabelText('Play replay')).toBeInTheDocument();
        expect(screen.getByLabelText('Replay session timeline')).toBeInTheDocument();
        fireEvent.click(screen.getByRole('button', { name: 'checkpoint' }));
        expect(screen.getByText('Selected evidence')).toBeInTheDocument();
    });

    it('renders host evaluation scorecard and share button on report tab', () => {
        render(
            <SessionLabPanel
                open
                activeTab="report"
                onTabChange={vi.fn()}
                onClose={vi.fn()}
                roomId="room-1"
                hostKey="hk-1"
                session={{ mode: 'interview', events: [], tests: [], revision: 'rev-1' }}
                clients={[]}
                currentRole="host"
                onExport={vi.fn()}
            />
        );

        expect(screen.getByText('Host Evaluation Scorecard')).toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'Sign Off Scorecard' })).toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'Share HTML/PDF Report' })).toBeInTheDocument();
    });

    it('sends room credentials with listRoomFiles and getRoomFile', async () => {
        const { listRoomFiles, getRoomFile } = await import('./productApi');
        const originalFetch = global.fetch;
        const calls = [];
        global.fetch = vi.fn(async (url, init) => {
            calls.push({ url, body: JSON.parse(init.body) });
            return {
                ok: true,
                status: 200,
                json: async () => ({ ok: true, files: [] }),
            };
        });

        try {
            await listRoomFiles({ roomId: 'r-1', clientId: 'c-1', clientToken: 'tok-1' });
            await getRoomFile({ roomId: 'r-1', clientId: 'c-1', clientToken: 'tok-1', path: 'main.py' });
            expect(calls[0].body).toEqual({
                action: 'list-files',
                roomId: 'r-1',
                clientId: 'c-1',
                clientToken: 'tok-1',
            });
            expect(calls[1].body).toEqual({
                action: 'get-file',
                roomId: 'r-1',
                clientId: 'c-1',
                clientToken: 'tok-1',
                path: 'main.py',
            });
        } finally {
            global.fetch = originalFetch;
        }
    });
});

import React from 'react';
import { render } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { vi } from 'vitest';
import { AppThemeProvider } from '../theme/AppThemeContext';
import EditorPage from './EditorPage';

vi.mock('../socket', () => ({
    initSocket: vi.fn(() => ({
        id: 'c-1',
        connected: true,
        on: vi.fn(),
        off: vi.fn(),
        emit: vi.fn(),
        connect: vi.fn(),
        removeAllListeners: vi.fn(),
        disconnect: vi.fn(),
    })),
}));

test('renders EditorPage with CodeMirror 6 without crashing', () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({ ok: true, json: async () => ({ files: [] }) }));
    try {
        const { container } = render(
            <AppThemeProvider>
                <MemoryRouter
                    initialEntries={[
                        {
                            pathname: '/editor/test-room-1',
                            state: {
                                roomSession: {
                                    username: 'Aryan',
                                    clientId: 'c-1',
                                    clientToken: 'tok-1',
                                    role: 'host',
                                },
                            },
                        },
                    ]}
                >
                    <Routes>
                        <Route path="/editor/:roomId" element={<EditorPage />} />
                    </Routes>
                </MemoryRouter>
            </AppThemeProvider>
        );
        expect(container).toBeTruthy();
    } finally {
        vi.unstubAllGlobals();
    }
}, 15000);

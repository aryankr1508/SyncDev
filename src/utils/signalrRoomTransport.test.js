import { vi, describe, it, expect, beforeEach, afterEach } from 'vitest';
import ACTIONS from '../Actions';

const mockHandlers = new Map();
let mockState = 'Disconnected';
const invokeSpy = vi.fn().mockResolvedValue(undefined);
const startSpy = vi.fn().mockImplementation(async () => {
    mockState = 'Connected';
});
const stopSpy = vi.fn().mockResolvedValue(undefined);

vi.mock('@microsoft/signalr', () => {
    class MockHubConnectionBuilder {
        withUrl() { return this; }
        withAutomaticReconnect() { return this; }
        configureLogging() { return this; }
        build() {
            return {
                get state() { return mockState; },
                on: (event, cb) => mockHandlers.set(event, cb),
                onreconnecting: (cb) => mockHandlers.set('__reconnecting', cb),
                onreconnected: (cb) => mockHandlers.set('__reconnected', cb),
                onclose: (cb) => mockHandlers.set('__close', cb),
                start: startSpy,
                stop: stopSpy,
                invoke: invokeSpy,
            };
        }
    }
    return {
        HubConnectionBuilder: MockHubConnectionBuilder,
        HubConnectionState: { Disconnected: 'Disconnected', Connected: 'Connected' },
        LogLevel: { Warning: 3 },
    };
});

import { SignalRRoomTransport } from './signalrRoomTransport';
import { initSocket } from '../socket';

describe('SignalRRoomTransport and initSocket', () => {
    beforeEach(() => {
        vi.useFakeTimers();
        mockHandlers.clear();
        mockState = 'Disconnected';
        invokeSpy.mockClear();
        startSpy.mockClear();
        stopSpy.mockClear();
    });

    afterEach(() => {
        vi.useRealTimers();
    });

    it('defaults initSocket to SignalRRoomTransport', () => {
        const transport = initSocket();
        expect(transport).toBeInstanceOf(SignalRRoomTransport);
    });

    it('invokes JoinRoom and debounces CodeChange', async () => {
        const transport = new SignalRRoomTransport('/hubs/room');
        const connected = vi.fn();
        transport.on('connect', connected);

        await transport.connect();
        expect(startSpy).toHaveBeenCalledTimes(1);
        expect(connected).toHaveBeenCalledTimes(1);

        transport.emit(ACTIONS.JOIN, {
            roomId: 'room-1',
            username: 'Aryan',
            clientToken: 'tok-123',
            createRoom: true,
            mode: 'interview',
        });

        expect(invokeSpy).toHaveBeenCalledWith('JoinRoom', expect.objectContaining({
            roomId: 'room-1',
            username: 'Aryan',
            clientId: transport.id,
            clientToken: 'tok-123',
            createRoom: true,
            mode: 'interview',
        }));

        transport.emit(ACTIONS.CODE_CHANGE, {
            roomId: 'room-1',
            code: 'print(42)',
            revision: 'rev-1',
            language: 'python',
        });

        vi.advanceTimersByTime(185);

        expect(invokeSpy).toHaveBeenCalledWith('SendCodeChange', expect.objectContaining({
            roomId: 'room-1',
            code: 'print(42)',
            revision: 'rev-1',
            language: 'python',
        }));
    });

    it('suppresses own code echo in session-state and emits remote updates', () => {
        const transport = new SignalRRoomTransport('/hubs/room');
        const onCode = vi.fn();
        const onState = vi.fn();
        transport.on(ACTIONS.CODE_CHANGE, onCode);
        transport.on(ACTIONS.SESSION_STATE, onState);

        mockHandlers.get('session-state')({
            clients: [{ socketId: transport.id, username: 'Me' }],
            code: 'local-code',
            revision: 'rev-self',
            authorId: transport.id,
            stateVersion: 'v1',
        });
        expect(onCode).not.toHaveBeenCalled();
        expect(onState).toHaveBeenCalledTimes(1);

        mockHandlers.get('session-state')({
            clients: [{ socketId: 'peer-1', username: 'Peer' }],
            code: 'peer-code',
            revision: 'rev-peer',
            authorId: 'peer-1',
            stateVersion: 'v2',
        });
        expect(onCode).toHaveBeenCalledWith({ code: 'peer-code', revision: 'rev-peer' });
        expect(onState).toHaveBeenCalledTimes(2);
    });

    it('forwards files-updated hub events to listeners', () => {
        const transport = new SignalRRoomTransport('/hubs/room');
        const onFilesUpdated = vi.fn();
        transport.on('files-updated', onFilesUpdated);

        mockHandlers.get('files-updated')({ roomId: 'room-1', action: 'save-file', path: 'app.js' });
        expect(onFilesUpdated).toHaveBeenCalledWith({ roomId: 'room-1', action: 'save-file', path: 'app.js' });
    });
});

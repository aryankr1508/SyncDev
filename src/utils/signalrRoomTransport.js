import { HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';
import ACTIONS from '../Actions';

const HEARTBEAT_INTERVAL = 12000;
const CODE_DEBOUNCE = 180;

const createClientId = () =>
    window.crypto?.randomUUID?.() ||
    `${Date.now()}-${Math.random().toString(16).slice(2)}`;

export class SignalRRoomTransport {
    constructor(hubUrl = '/hubs/room') {
        this.hubUrl = hubUrl;
        this.id = createClientId();
        this.connected = false;
        this.listeners = new Map();
        this.clients = new Map();
        this.roomId = '';
        this.clientToken = '';
        this.lastRevision = '';
        this.lastStateVersion = '';
        this.heartbeatTimer = null;
        this.codeTimer = null;

        this.connection = new HubConnectionBuilder()
            .withUrl(this.hubUrl)
            .withAutomaticReconnect([0, 500, 1500, 3000, 5000])
            .configureLogging(LogLevel.Warning)
            .build();

        this.bindHubHandlers();
    }

    bindHubHandlers() {
        this.connection.on('joined', (payload) => {
            this.notify(ACTIONS.JOINED, payload);
        });

        this.connection.on('disconnected', (payload) => {
            this.notify(ACTIONS.DISCONNECTED, payload);
        });

        this.connection.on('code-change', (payload) => {
            if (payload?.revision) {
                this.lastRevision = payload.revision;
            }
            this.notify(ACTIONS.CODE_CHANGE, payload);
        });

        this.connection.on('session-state', (state = {}) => {
            const {
                clients = [],
                code = '',
                revision = '',
                authorId = '',
                stateVersion = '',
            } = state;

            this.clients = new Map(clients.map((client) => [client.socketId, client]));

            if (revision && revision !== this.lastRevision) {
                this.lastRevision = revision;
                if (authorId !== this.id) {
                    this.notify(ACTIONS.CODE_CHANGE, { code, revision });
                }
            }

            if (!stateVersion || stateVersion !== this.lastStateVersion) {
                this.lastStateVersion = stateVersion;
                this.notify(ACTIONS.SESSION_STATE, state);
            }
        });

        this.connection.on('room-error', (payload) => {
            this.notify('room-error', payload);
        });

        this.connection.on('execution-completed', (payload) => {
            this.notify('execution-completed', payload);
        });

        this.connection.on('copilot-update', (payload) => {
            this.notify('copilot-update', payload);
        });

        this.connection.on('files-updated', (payload) => {
            this.notify('files-updated', payload);
        });

        this.connection.onreconnecting((error) => {
            this.connected = false;
            this.notify('connect_error', error || new Error('Reconnecting...'));
        });

        this.connection.onreconnected(() => {
            this.connected = true;
            this.notify('connect');
        });

        this.connection.onclose((error) => {
            this.connected = false;
            this.notify('disconnect', error ? 'transport error' : 'io client disconnect');
        });
    }

    on(event, callback) {
        const callbacks = this.listeners.get(event) || new Set();
        callbacks.add(callback);
        this.listeners.set(event, callbacks);
        return this;
    }

    off(event, callback) {
        this.listeners.get(event)?.delete(callback);
        return this;
    }

    removeAllListeners() {
        this.listeners.clear();
    }

    notify(event, payload) {
        this.listeners.get(event)?.forEach((callback) => callback(payload));
    }

    async connect() {
        if (this.connection.state !== HubConnectionState.Disconnected) {
            return;
        }
        try {
            await this.connection.start();
            this.connected = true;
            this.startHeartbeat();
            this.notify('connect');
        } catch (error) {
            this.connected = false;
            this.notify('connect_error', error);
        }
    }

    disconnect() {
        window.clearInterval(this.heartbeatTimer);
        window.clearTimeout(this.codeTimer);

        if (this.roomId && this.clientToken) {
            fetch('/api/room-sync', {
                method: 'POST',
                headers: { 'content-type': 'application/json' },
                body: JSON.stringify({
                    action: 'leave',
                    roomId: this.roomId,
                    clientId: this.id,
                    clientToken: this.clientToken,
                }),
                keepalive: true,
            }).catch(() => undefined);
        }

        this.connected = false;
        this.connection.stop().catch(() => undefined);
    }

    startHeartbeat() {
        window.clearInterval(this.heartbeatTimer);
        this.heartbeatTimer = window.setInterval(() => {
            if (this.connection.state === HubConnectionState.Connected && this.roomId) {
                this.connection.invoke('Heartbeat').catch(() => undefined);
            }
        }, HEARTBEAT_INTERVAL);
    }

    emit(event, payload = {}) {
        if (event === ACTIONS.JOIN) {
            this.roomId = payload.roomId || '';
            this.clientToken = payload.clientToken || '';
            this.connection
                .invoke('JoinRoom', {
                    roomId: payload.roomId,
                    username: payload.username,
                    clientId: this.id,
                    clientToken: payload.clientToken,
                    hostKey: payload.hostKey,
                    createRoom: Boolean(payload.createRoom),
                    mode: payload.mode,
                })
                .catch((error) => this.notify('room-error', { message: error.message }));
        } else if (event === ACTIONS.CODE_CHANGE) {
            window.clearTimeout(this.codeTimer);
            this.lastRevision = payload.revision || this.lastRevision;
            this.codeTimer = window.setTimeout(() => {
                if (this.connection.state !== HubConnectionState.Connected) return;
                this.connection
                    .invoke('SendCodeChange', {
                        roomId: payload.roomId || this.roomId,
                        code: payload.code,
                        revision: payload.revision,
                        language: payload.language,
                        eventId: payload.eventId || payload.revision,
                    })
                    .catch((error) => this.notify('room-error', { message: error.message }));
            }, CODE_DEBOUNCE);
        } else if (event === ACTIONS.SESSION_COMMAND) {
            if (this.connection.state !== HubConnectionState.Connected) return this;
            this.connection
                .invoke('SendSessionCommand', payload)
                .catch((error) => this.notify('room-error', { message: error.message }));
        }
        return this;
    }
}

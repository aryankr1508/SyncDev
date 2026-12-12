import { io } from 'socket.io-client';
import { SignalRRoomTransport } from './utils/signalrRoomTransport';
import { VercelRoomTransport } from './utils/vercelRoomTransport';

const getBackendBaseUrl = () => {
    if (process.env.REACT_APP_BACKEND_URL) {
        return process.env.REACT_APP_BACKEND_URL.replace(/\/$/, '');
    }

    return process.env.NODE_ENV === 'production'
        ? window.location.origin
        : 'http://localhost:5001';
};

export const initSocket = () => {
    const transport = process.env.REACT_APP_SYNC_TRANSPORT;
    const isVercel = window.location.hostname.endsWith('.vercel.app');

    if (transport === 'signalr') {
        const base = process.env.REACT_APP_BACKEND_URL
            ? process.env.REACT_APP_BACKEND_URL.replace(/\/$/, '')
            : '';
        return new SignalRRoomTransport(`${base}/hubs/room`);
    }

    if (transport === 'vercel' || (!process.env.REACT_APP_BACKEND_URL && isVercel)) {
        return new VercelRoomTransport();
    }

    return io(getBackendBaseUrl(), {
        autoConnect: false,
        forceNew: true,
        reconnection: true,
        reconnectionAttempts: Infinity,
        reconnectionDelay: 500,
        reconnectionDelayMax: 5000,
        timeout: 10000,
        transports: ['websocket', 'polling'],
    });
};

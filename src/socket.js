import { SignalRRoomTransport } from './utils/signalrRoomTransport';
import { VercelRoomTransport } from './utils/vercelRoomTransport';

export const initSocket = () => {
    const transport = process.env.REACT_APP_SYNC_TRANSPORT || 'signalr';
    const base = process.env.REACT_APP_BACKEND_URL
        ? process.env.REACT_APP_BACKEND_URL.replace(/\/$/, '')
        : '';

    if (transport === 'vercel') {
        return new VercelRoomTransport(`${base}/api/room-sync`);
    }

    return new SignalRRoomTransport(`${base}/hubs/room`);
};

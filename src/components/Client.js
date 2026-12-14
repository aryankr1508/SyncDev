import React from 'react';
import { t } from '../i18n/messages';

const AVATAR_COLORS = ['#0ea5e9', '#10b981', '#8b5cf6', '#f59e0b', '#ec4899', '#6366f1'];

const getInitials = (name = '') => {
    const parts = String(name).trim().split(/\s+/).filter(Boolean);
    if (parts.length === 0) return '?';
    if (parts.length === 1) return parts[0].slice(0, 2).toUpperCase();
    return `${parts[0][0]}${parts[1][0]}`.toUpperCase();
};

const getAvatarColor = (name = '') => {
    let hash = 0;
    for (let i = 0; i < name.length; i++) {
        hash = (hash * 31 + name.charCodeAt(i)) | 0;
    }
    return AVATAR_COLORS[Math.abs(hash) % AVATAR_COLORS.length];
};

const Client = ({
    username,
    role = 'participant',
    isCurrent,
    canManageRole,
    onRoleChange,
}) => (
    <div className="group flex min-w-0 items-center gap-3 rounded-xl border border-transparent px-1 py-2.5 transition duration-200 hover:border-slate-200 hover:bg-slate-50 dark:hover:border-white/[0.06] dark:hover:bg-white/[0.035]">
        <div className="relative shrink-0">
            <div
                aria-hidden="true"
                style={{ backgroundColor: getAvatarColor(username) }}
                className="flex h-9 w-9 items-center justify-center rounded-[12px] text-xs font-bold text-white"
            >
                {getInitials(username)}
            </div>
            <span className="absolute -bottom-0.5 -right-0.5 h-2.5 w-2.5 rounded-full border-2 border-white bg-sync shadow-[0_0_8px_rgba(74,237,136,0.75)] dark:border-[#080c20]" />
        </div>
        <div className="min-w-0 flex-1">
            <div className="flex items-center gap-2">
                <span className="truncate text-sm font-medium text-slate-800 dark:text-white/90">
                    {username}
                </span>
                <span
                    className={`rounded-full px-2 py-0.5 text-[9px] font-bold ${
                        role === 'host'
                            ? 'bg-sync/10 text-sync'
                            : role === 'observer'
                              ? 'bg-violet-500/10 text-violet-500'
                              : 'bg-slate-100 text-slate-500 dark:bg-white/5 dark:text-[#8992a8]'
                    }`}
                >
                    {role}
                </span>
            </div>
            {canManageRole ? (
                <select
                    value={role}
                    onChange={(event) => onRoleChange(event.target.value)}
                    className="mt-1 w-full cursor-pointer bg-transparent text-[10px] font-semibold text-slate-400 outline-none dark:text-[#727991]"
                    aria-label={`Change ${username}'s role`}
                >
                    <option value="participant">{t('client.canEdit')}</option>
                    <option value="observer">{t('client.readOnly')}</option>
                </select>
            ) : (
                isCurrent && (
                    <span className="mt-0.5 block text-[10px] text-slate-400 dark:text-[#727991]">
                        {t('common.you')}
                    </span>
                )
            )}
        </div>
    </div>
);

export default Client;

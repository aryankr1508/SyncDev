import React, { useEffect, useState } from 'react';
import { Activity, DollarSign, RefreshCw, ShieldCheck } from 'lucide-react';
import { Button } from '../ui';
import { t } from '../i18n/messages';

const AdminDashboardPanel = ({ workspaceId, locale = 'en' }) => {
    const [overview, setOverview] = useState(null);
    const [loading, setLoading] = useState(false);
    const [errorKey, setErrorKey] = useState('');

    const loadOverview = async () => {
        if (!workspaceId) return;
        setLoading(true);
        setErrorKey('');
        try {
            const resp = await fetch(`/api/workspaces/${encodeURIComponent(workspaceId)}/admin/overview`, {
                credentials: 'same-origin',
            });
            if (!resp.ok) {
                setErrorKey('admin.unavailable');
                setOverview(null);
                return;
            }
            const data = await resp.json();
            setOverview(data);
        } catch {
            setErrorKey('admin.unavailable');
        } finally {
            setLoading(false);
        }
    };

    useEffect(() => {
        loadOverview();
    }, [workspaceId]);

    const meters = Array.isArray(overview?.meters) ? overview.meters : [];
    const totalAiRuns = meters.reduce((acc, m) => acc + (m.aiRunCount || 0), 0);
    const totalExecutions = meters.reduce((acc, m) => acc + (m.executionCount || 0), 0);
    const totalCost = overview?.estimatedCostUsd?.total ?? 0;

    return (
        <section
            aria-label={t('admin.title', locale)}
            className="rounded-[var(--sd-radius-md)] border border-[var(--sd-border-subtle)] bg-[var(--sd-bg-surface)] p-4 text-[var(--sd-text-primary)]"
        >
            <div className="mb-3 flex items-center justify-between gap-2">
                <div>
                    <h2 className="flex items-center gap-1.5 text-sm font-bold">
                        <ShieldCheck className="h-4 w-4 text-[var(--sd-accent)]" />
                        <span>{t('admin.title', locale)}</span>
                    </h2>
                    <p className="text-xs text-[var(--sd-text-secondary)]">{t('admin.subtitle', locale)}</p>
                </div>
                <Button variant="outline" onClick={loadOverview} disabled={loading}>
                    <RefreshCw className="h-3.5 w-3.5" />
                    <span>{t('common.refresh', locale)}</span>
                </Button>
            </div>

            {errorKey && (
                <p className="text-xs text-[var(--sd-danger)]">{t(errorKey, locale)}</p>
            )}

            {overview && (
                <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
                    <div className="rounded-[var(--sd-radius-sm)] bg-[var(--sd-bg-elevated)] p-2.5">
                        <div className="text-[11px] text-[var(--sd-text-secondary)]">{t('admin.plan', locale)}</div>
                        <div className="text-sm font-bold uppercase">{overview.plan}</div>
                    </div>
                    <div className="rounded-[var(--sd-radius-sm)] bg-[var(--sd-bg-elevated)] p-2.5">
                        <div className="flex items-center gap-1 text-[11px] text-[var(--sd-text-secondary)]">
                            <Activity className="h-3 w-3" />
                            <span>{t('admin.aiRuns', locale)}</span>
                        </div>
                        <div className="text-sm font-bold">{totalAiRuns}</div>
                    </div>
                    <div className="rounded-[var(--sd-radius-sm)] bg-[var(--sd-bg-elevated)] p-2.5">
                        <div className="text-[11px] text-[var(--sd-text-secondary)]">{t('admin.executions', locale)}</div>
                        <div className="text-sm font-bold">{totalExecutions}</div>
                    </div>
                    <div className="rounded-[var(--sd-radius-sm)] bg-[var(--sd-bg-elevated)] p-2.5">
                        <div className="flex items-center gap-1 text-[11px] text-[var(--sd-text-secondary)]">
                            <DollarSign className="h-3 w-3" />
                            <span>{t('admin.estimatedCost', locale)}</span>
                        </div>
                        <div className="text-sm font-bold">{`$${Number(totalCost).toFixed(4)}`}</div>
                    </div>
                </div>
            )}
        </section>
    );
};

export default AdminDashboardPanel;

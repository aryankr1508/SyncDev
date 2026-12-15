import React, { useEffect, useRef, useState } from 'react';
import toast from 'react-hot-toast';
import { t } from '../../i18n/messages';

/**
 * A fenced code block from an AI answer: language label, Copy button, and a scrollable monospace body, so code is
 * visually separate from the explanation around it. The text is rendered as plain text (never as HTML).
 */
const CodeBlock = ({ code, language }) => {
    const [copied, setCopied] = useState(false);
    const resetTimer = useRef(null);

    useEffect(() => () => window.clearTimeout(resetTimer.current), []);

    const copy = async () => {
        try {
            await navigator.clipboard.writeText(code);
            setCopied(true);
            window.clearTimeout(resetTimer.current);
            resetTimer.current = window.setTimeout(() => setCopied(false), 1600);
        } catch (error) {
            toast.error(t('copilot.copyFailed'));
        }
    };

    return (
        <div className="my-2 overflow-hidden rounded-lg border border-slate-300 bg-slate-900 dark:border-[#29344e] dark:bg-[#050914]">
            <div className="flex items-center justify-between border-b border-white/10 bg-white/5 px-2.5 py-1">
                <span className="text-[10px] font-bold uppercase tracking-wide text-slate-300">
                    {language || t('copilot.codeLabel')}
                </span>
                <button
                    type="button"
                    onClick={copy}
                    className="rounded px-1.5 py-0.5 text-[10px] font-bold text-slate-300 transition hover:bg-white/10 hover:text-white focus-visible:outline focus-visible:outline-2 focus-visible:outline-sync"
                >
                    {copied ? t('copilot.copied') : t('copilot.copy')}
                </button>
            </div>
            <pre className="max-h-80 overflow-auto p-2.5 font-mono text-[11px] leading-5 text-slate-100">
                <code>{code}</code>
            </pre>
        </div>
    );
};

export default CodeBlock;

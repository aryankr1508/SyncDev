import React from 'react';
import Markdown from 'react-markdown';
import remarkGfm from 'remark-gfm';
import CodeBlock from './CodeBlock';

// Model output is untrusted. Raw HTML is never rendered (react-markdown shows it as text), images are dropped
// (a remote image URL could leak code or prompts to a third party), and only http(s) links are clickable.
const SAFE_LINK = /^https?:\/\//i;

const components = {
    // CodeBlock draws its own <pre>, so the wrapper element is passed through.
    pre: ({ children }) => <>{children}</>,
    code: ({ className, children }) => {
        const text = String(children ?? '');
        const language = /language-([\w+#.-]+)/.exec(className || '')?.[1];
        // Fenced blocks end with a newline (or carry a language); inline code never does.
        if (language || text.endsWith('\n')) {
            return <CodeBlock code={text.replace(/\n$/, '')} language={language} />;
        }
        return (
            <code className="rounded bg-slate-200/80 px-1 py-0.5 font-mono text-[0.92em] text-slate-800 dark:bg-white/10 dark:text-slate-100">
                {children}
            </code>
        );
    },
    a: ({ href, children }) =>
        SAFE_LINK.test(href || '') ? (
            <a
                href={href}
                target="_blank"
                rel="noopener noreferrer"
                className="font-semibold text-sky-600 underline decoration-sky-400/50 underline-offset-2 dark:text-sky-300"
            >
                {children}
            </a>
        ) : (
            <span>{children}</span>
        ),
    img: ({ alt }) => <span>{alt}</span>,
    h1: ({ children }) => <h3 className="mt-3 text-sm font-extrabold text-slate-900 first:mt-0 dark:text-white">{children}</h3>,
    h2: ({ children }) => <h4 className="mt-3 text-[13px] font-extrabold text-slate-900 first:mt-0 dark:text-white">{children}</h4>,
    h3: ({ children }) => <h5 className="mt-2 text-xs font-bold text-slate-900 first:mt-0 dark:text-white">{children}</h5>,
    h4: ({ children }) => <h6 className="mt-2 text-xs font-bold text-slate-700 first:mt-0 dark:text-slate-200">{children}</h6>,
    p: ({ children }) => <p className="leading-relaxed">{children}</p>,
    ul: ({ children }) => <ul className="list-disc space-y-1 pl-5">{children}</ul>,
    ol: ({ children }) => <ol className="list-decimal space-y-1 pl-5">{children}</ol>,
    li: ({ children }) => <li className="pl-0.5 leading-relaxed">{children}</li>,
    blockquote: ({ children }) => (
        <blockquote className="border-l-2 border-sync/60 pl-3 text-slate-600 dark:text-slate-300">{children}</blockquote>
    ),
    hr: () => <hr className="my-3 border-slate-200 dark:border-white/10" />,
    table: ({ children }) => (
        <div className="overflow-x-auto">
            <table className="w-full border-collapse text-left text-[11px]">{children}</table>
        </div>
    ),
    th: ({ children }) => (
        <th className="border border-slate-200 bg-slate-100 px-2 py-1 font-bold dark:border-white/10 dark:bg-white/5">{children}</th>
    ),
    td: ({ children }) => <td className="border border-slate-200 px-2 py-1 dark:border-white/10">{children}</td>,
};

const MarkdownMessage = ({ content }) => (
    <div className="space-y-2 break-words text-xs text-slate-800 dark:text-slate-100">
        <Markdown remarkPlugins={[remarkGfm]} components={components}>
            {content || ''}
        </Markdown>
    </div>
);

export default MarkdownMessage;

import React, { useEffect, useRef } from 'react';
import { Compartment, EditorState } from '@codemirror/state';
import { EditorView, keymap, placeholder as cmPlaceholder } from '@codemirror/view';
import { basicSetup } from 'codemirror';
import { indentWithTab } from '@codemirror/commands';
import { javascript } from '@codemirror/lang-javascript';
import { python } from '@codemirror/lang-python';
import { java } from '@codemirror/lang-java';
import { cpp } from '@codemirror/lang-cpp';
import { go } from '@codemirror/lang-go';
import { rust } from '@codemirror/lang-rust';
import { php } from '@codemirror/lang-php';
import { sql } from '@codemirror/lang-sql';
import { html } from '@codemirror/lang-html';
import { css } from '@codemirror/lang-css';
import { markdown } from '@codemirror/lang-markdown';
import { yaml } from '@codemirror/lang-yaml';
import { xml } from '@codemirror/lang-xml';
import { oneDark } from '@codemirror/theme-one-dark';

import ACTIONS from '../Actions';
import { detectLanguage } from '../editor/languages';
import { EDITOR_THEME_MAP } from '../editor/themes';

const getLanguageExtension = (languageId) => {
    switch (languageId) {
        case 'javascript':
            return javascript();
        case 'typescript':
            return javascript({ typescript: true });
        case 'jsx':
            return javascript({ jsx: true });
        case 'tsx':
            return javascript({ jsx: true, typescript: true });
        case 'json':
            return javascript({ typescript: false });
        case 'python':
            return python();
        case 'java':
        case 'csharp':
        case 'kotlin':
            return java();
        case 'c':
        case 'cpp':
            return cpp();
        case 'go':
            return go();
        case 'rust':
            return rust();
        case 'php':
            return php();
        case 'sql':
            return sql();
        case 'html':
            return html();
        case 'css':
        case 'scss':
            return css();
        case 'markdown':
            return markdown();
        case 'yaml':
            return yaml();
        case 'xml':
            return xml();
        default:
            return [];
    }
};

const buildSurfaceTheme = (themeId, fontSize) => {
    const theme = EDITOR_THEME_MAP[themeId] || EDITOR_THEME_MAP.dracula;
    const base = EditorView.theme(
        {
            '&': {
                height: '100%',
                minHeight: '100%',
                fontSize: `${fontSize}px`,
                backgroundColor: theme.background,
                fontFamily: 'ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace',
            },
            '.cm-scroller': {
                overflow: 'auto',
                lineHeight: '1.6',
            },
            '.cm-gutters': {
                backgroundColor: theme.gutter,
                color: theme.lineNumber,
                borderRight: 'none',
            },
            '.cm-activeLine, .cm-activeLineGutter': {
                backgroundColor: theme.activeLine,
            },
            '.cm-cursor': {
                borderLeftColor: theme.cursor,
            },
            '.cm-content': {
                caretColor: theme.cursor,
            },
            '.cm-placeholder': {
                color: theme.placeholder,
            },
        },
        { dark: theme.appearance === 'dark' }
    );
    return theme.appearance === 'dark' ? [oneDark, base] : [base];
};

const Editor = ({
    socket,
    roomId,
    language,
    theme,
    fontSize,
    wordWrap,
    placeholder = 'Start typing your code...',
    autoDetect,
    onCodeChange,
    onCursorChange,
    onLanguageDetected,
    onRevisionChange,
    onSave,
    readOnly = false,
}) => {
    const hostRef = useRef(null);
    const viewRef = useRef(null);
    const socketRef = useRef(socket);
    const languageRef = useRef(language);
    const autoDetectRef = useRef(autoDetect);
    const isRemoteUpdateRef = useRef(false);
    const compartmentsRef = useRef({
        language: new Compartment(),
        theme: new Compartment(),
        wrap: new Compartment(),
        readOnly: new Compartment(),
        placeholder: new Compartment(),
    });
    const callbacksRef = useRef({
        onCodeChange,
        onCursorChange,
        onLanguageDetected,
        onRevisionChange,
        onSave,
    });
    const initialOptionsRef = useRef({
        language,
        theme,
        fontSize,
        wordWrap,
        placeholder,
        readOnly,
    });

    socketRef.current = socket;
    languageRef.current = language;
    autoDetectRef.current = autoDetect;
    callbacksRef.current = {
        onCodeChange,
        onCursorChange,
        onLanguageDetected,
        onRevisionChange,
        onSave,
    };

    useEffect(() => {
        if (!hostRef.current) return undefined;

        let detectionTimer;
        const initial = initialOptionsRef.current;
        const c = compartmentsRef.current;

        const reportCursor = (state) => {
            const sel = state.selection.main;
            const line = state.doc.lineAt(sel.head);
            callbacksRef.current.onCursorChange?.({
                line: line.number,
                column: sel.head - line.from + 1,
                selected: Math.abs(sel.to - sel.from),
            });
        };

        const scheduleDetection = (code) => {
            if (!autoDetectRef.current) return;
            window.clearTimeout(detectionTimer);
            detectionTimer = window.setTimeout(() => {
                callbacksRef.current.onLanguageDetected?.(detectLanguage(code));
            }, 450);
        };

        const state = EditorState.create({
            doc: '',
            extensions: [
                basicSetup,
                keymap.of([
                    indentWithTab,
                    {
                        key: 'Mod-s',
                        run: () => {
                            callbacksRef.current.onSave?.();
                            return true;
                        },
                    },
                ]),
                EditorView.contentAttributes.of({
                    'aria-label': 'Collaborative code editor',
                }),
                c.language.of(getLanguageExtension(initial.language)),
                c.theme.of(buildSurfaceTheme(initial.theme, initial.fontSize)),
                c.wrap.of(initial.wordWrap ? EditorView.lineWrapping : []),
                c.readOnly.of(EditorState.readOnly.of(Boolean(initial.readOnly))),
                c.placeholder.of(cmPlaceholder(initial.placeholder || '')),
                EditorView.updateListener.of((update) => {
                    if (update.selectionSet || update.docChanged) {
                        reportCursor(update.state);
                    }
                    if (!update.docChanged) {
                        return;
                    }
                    const code = update.state.doc.toString();
                    const isLocal = !isRemoteUpdateRef.current;
                    const revision = isLocal
                        ? `${Date.now()}-${socketRef.current?.id || 'local'}-${Math.random().toString(36).slice(2, 8)}`
                        : '';
                    callbacksRef.current.onCodeChange?.(code, {
                        revision,
                        local: isLocal,
                    });
                    if (revision) {
                        callbacksRef.current.onRevisionChange?.(revision);
                    }
                    scheduleDetection(code);

                    if (isLocal && socketRef.current?.connected) {
                        socketRef.current.emit(ACTIONS.CODE_CHANGE, {
                            roomId,
                            code,
                            revision,
                            language: languageRef.current,
                            eventId: revision,
                        });
                    }
                }),
            ],
        });

        const view = new EditorView({
            state,
            parent: hostRef.current,
        });
        viewRef.current = view;
        reportCursor(view.state);

        return () => {
            window.clearTimeout(detectionTimer);
            view.destroy();
            viewRef.current = null;
        };
    }, [roomId]);

    useEffect(() => {
        const view = viewRef.current;
        if (!view) return;
        const c = compartmentsRef.current;
        view.dispatch({
            effects: [
                c.language.reconfigure(getLanguageExtension(language)),
                c.theme.reconfigure(buildSurfaceTheme(theme, fontSize)),
                c.wrap.reconfigure(wordWrap ? EditorView.lineWrapping : []),
                c.readOnly.reconfigure(EditorState.readOnly.of(Boolean(readOnly))),
                c.placeholder.reconfigure(cmPlaceholder(placeholder || '')),
            ],
        });

        if (autoDetect) {
            callbacksRef.current.onLanguageDetected?.(
                detectLanguage(view.state.doc.toString())
            );
        }
    }, [autoDetect, fontSize, language, placeholder, readOnly, theme, wordWrap]);

    useEffect(() => {
        if (!socket) {
            return undefined;
        }

        const handleCodeChange = ({ code, revision }) => {
            const view = viewRef.current;
            if (typeof code !== 'string' || !view) return;
            const current = view.state.doc.toString();
            if (code === current) return;

            callbacksRef.current.onRevisionChange?.(revision || '');
            const head = Math.min(view.state.selection.main.head, code.length);
            isRemoteUpdateRef.current = true;
            try {
                view.dispatch({
                    changes: { from: 0, to: current.length, insert: code },
                    selection: { anchor: head },
                });
            } finally {
                isRemoteUpdateRef.current = false;
            }
        };

        socket.on(ACTIONS.CODE_CHANGE, handleCodeChange);
        return () => {
            socket.off(ACTIONS.CODE_CHANGE, handleCodeChange);
        };
    }, [socket]);

    const resolvedTheme = EDITOR_THEME_MAP[theme] || EDITOR_THEME_MAP.dracula;

    return (
        <div className="relative h-full min-h-[440px] overflow-hidden lg:min-h-0">
            <div ref={hostRef} className="h-full min-h-[440px] lg:min-h-0" />
            <div
                className="pointer-events-none absolute inset-y-0 right-0 z-20 w-[116px] border-l"
                style={{
                    borderColor:
                        resolvedTheme.appearance === 'dark'
                            ? 'rgba(255, 255, 255, 0.07)'
                            : 'rgba(15, 23, 42, 0.06)',
                    backgroundColor:
                        resolvedTheme.appearance === 'dark'
                            ? 'rgba(0, 0, 0, 0.035)'
                            : 'rgba(255, 255, 255, 0.18)',
                }}
            >
                <span
                    className="absolute left-3 right-2 top-5 h-1 rounded-full bg-sync shadow-[0_0_10px_rgba(83,226,156,0.25)]"
                    style={{
                        backgroundColor: resolvedTheme.preview,
                    }}
                />
            </div>
        </div>
    );
};

export default Editor;

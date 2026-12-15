import { describe, expect, test } from 'vitest';
import { createSseParser } from './sseParser';

const collect = () => {
    const events = [];
    return { events, parser: createSseParser((e) => events.push(e)) };
};

describe('createSseParser', () => {
    test('parses named events with JSON data', () => {
        const { events, parser } = collect();
        parser.push('event: token\ndata: {"text":"Hi"}\n\nevent: done\ndata: {"ok":true}\n\n');
        expect(events).toEqual([
            { event: 'token', data: '{"text":"Hi"}' },
            { event: 'done', data: '{"ok":true}' },
        ]);
    });

    test('reassembles events split across network chunks, even inside a CRLF pair', () => {
        const { events, parser } = collect();
        parser.push('event: tok');
        parser.push('en\r');
        parser.push('\ndata: {"text":"a"}\r\n');
        expect(events).toEqual([]);
        parser.push('\r\nevent: token\ndata: {"text":"b"}\n\n');
        expect(events.map((e) => e.data)).toEqual(['{"text":"a"}', '{"text":"b"}']);
    });

    test('ignores comments and joins multi-line data', () => {
        const { events, parser } = collect();
        parser.push(': keep-alive\n\nevent: note\ndata: line1\ndata: line2\n\n');
        expect(events).toEqual([{ event: 'note', data: 'line1\nline2' }]);
    });

    test('defaults the event name and flushes an unterminated final event', () => {
        const { events, parser } = collect();
        parser.push('data: tail');
        expect(events).toEqual([]);
        parser.flush();
        expect(events).toEqual([{ event: 'message', data: 'tail' }]);
    });
});

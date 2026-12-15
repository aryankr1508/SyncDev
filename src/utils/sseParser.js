/**
 * Minimal Server-Sent Events parser for `fetch()` response bodies.
 *
 * Feed decoded text with `push()`; every complete event (terminated by a blank line) is passed to `onEvent` as
 * `{ event, data }`. Network chunks can split an event anywhere, including inside a CRLF pair, so incomplete data is
 * buffered until the terminating blank line arrives. `flush()` delivers a final event that lacks its terminator.
 */
export const createSseParser = (onEvent) => {
    let buffer = '';

    const dispatch = (block) => {
        let event = 'message';
        const dataLines = [];

        block.split('\n').forEach((line) => {
            if (!line || line.startsWith(':')) return; // blank line or comment/keep-alive

            const separator = line.indexOf(':');
            const field = separator === -1 ? line : line.slice(0, separator);
            let value = separator === -1 ? '' : line.slice(separator + 1);
            if (value.startsWith(' ')) value = value.slice(1);

            if (field === 'event') event = value;
            else if (field === 'data') dataLines.push(value);
        });

        if (dataLines.length > 0) {
            onEvent({ event, data: dataLines.join('\n') });
        }
    };

    return {
        push(text) {
            buffer = (buffer + text).replace(/\r\n/g, '\n');
            let boundary = buffer.indexOf('\n\n');
            while (boundary !== -1) {
                dispatch(buffer.slice(0, boundary));
                buffer = buffer.slice(boundary + 2);
                boundary = buffer.indexOf('\n\n');
            }
        },
        flush() {
            if (buffer.trim()) dispatch(buffer);
            buffer = '';
        },
    };
};

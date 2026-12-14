import { describe, expect, test } from 'vitest';
import { ALL_MESSAGE_KEYS, mapServerErrorCode, t, toPseudoLocale } from './messages';

describe('i18n messages & pseudo-locale', () => {
    test('every message key translates in en and pseudo-locale', () => {
        expect(ALL_MESSAGE_KEYS.length).toBeGreaterThan(5);
        for (const key of ALL_MESSAGE_KEYS) {
            const en = t(key, 'en');
            const pseudo = t(key, 'pseudo');
            expect(en).not.toBe(key);
            expect(pseudo).toMatch(/^\[.*\]$/);
            expect(pseudo).not.toBe(`[${en}]`);
        }
    });

    test('maps stable server error codes cleanly', () => {
        expect(mapServerErrorCode('MAINTENANCE_READ_ONLY')).toContain('maintenance');
        expect(toPseudoLocale('Plan')).toMatch(/^\[.*\]$/);
    });
});

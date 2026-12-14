import enMessages from '../../messages/en.json';

const PSEUDO_MAP = {
    a: 'å', b: 'ƀ', c: 'ç', d: 'đ', e: 'ë', f: 'ƒ', g: 'ğ', h: 'ħ',
    i: 'ï', j: 'ĵ', k: 'ķ', l: 'ł', m: 'ɱ', n: 'ñ', o: 'ø', p: 'þ',
    q: 'q', r: 'ř', s: 'ş', t: 'ŧ', u: 'ü', v: 'ṽ', w: 'ŵ', x: 'ẋ',
    y: 'ÿ', z: 'ž',
};

export const toPseudoLocale = (text) =>
    `[${String(text).replace(/[a-z]/gi, (ch) => {
        const mapped = PSEUDO_MAP[ch.toLowerCase()] || ch;
        return ch === ch.toUpperCase() ? mapped.toUpperCase() : mapped;
    })}]`;

export const t = (key, paramsOrLocale = 'en', maybeLocale = 'en') => {
    const isParams = paramsOrLocale && typeof paramsOrLocale === 'object';
    const params = isParams ? paramsOrLocale : null;
    const locale = isParams ? maybeLocale : (paramsOrLocale || 'en');

    const base = enMessages[key];
    if (!base) return key;

    let formatted = base;
    if (params) {
        formatted = base.replace(/\{\{(\w+)\}\}/g, (_, name) =>
            params[name] !== undefined && params[name] !== null ? String(params[name]) : ''
        );
    }

    return locale === 'pseudo' ? toPseudoLocale(formatted) : formatted;
};

export const mapServerErrorCode = (errorCode, fallbackKey = 'errors.UNAUTHORIZED') =>
    enMessages[`errors.${errorCode}`] ? t(`errors.${errorCode}`) : t(fallbackKey);

export const ALL_MESSAGE_KEYS = Object.keys(enMessages);

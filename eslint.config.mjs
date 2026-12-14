import i18nextPlugin from 'eslint-plugin-i18next';

export default [
    {
        ignores: ['services/**', 'node_modules/**', 'dist/**', 'tests/**', 'src/**/*.test.js', 'src/setupTests.js'],
    },
    {
        files: ['src/**/*.js', 'src/**/*.jsx'],
        plugins: {
            i18next: i18nextPlugin,
        },
        languageOptions: {
            ecmaVersion: 'latest',
            sourceType: 'module',
            parserOptions: {
                ecmaFeatures: { jsx: true },
            },
        },
        rules: {
            'i18next/no-literal-string': [
                'error',
                {
                    mode: 'jsx-text-only',
                },
            ],
        },
    },
];

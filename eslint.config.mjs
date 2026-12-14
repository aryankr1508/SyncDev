import i18nextPlugin from 'eslint-plugin-i18next';

export default [
    {
        ignores: ['services/**', 'node_modules/**', 'dist/**', 'tests/**'],
    },
    {
        files: ['src/**/*.js', 'src/**/*.jsx'],
        languageOptions: {
            ecmaVersion: 'latest',
            sourceType: 'module',
            parserOptions: {
                ecmaFeatures: { jsx: true },
            },
        },
        rules: {},
    },
    {
        files: ['src/components/AdminDashboardPanel.js', 'src/ui/**/*.js'],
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

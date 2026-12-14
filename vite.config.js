import { defineConfig, loadEnv, transformWithEsbuild } from 'vite';
import react from '@vitejs/plugin-react';

const jsxInJsPlugin = () => ({
    name: 'jsx-in-js',
    enforce: 'pre',
    async transform(code, id) {
        if (!id.match(/\/src\/.*\.js$/)) return null;
        return transformWithEsbuild(code, id, {
            loader: 'jsx',
            jsx: 'automatic',
        });
    },
});

export default defineConfig(({ mode }) => {
    const env = loadEnv(mode, process.cwd(), '');

    return {
        plugins: [jsxInJsPlugin(), react()],
        define: {
            'process.env.REACT_APP_SYNC_TRANSPORT': JSON.stringify(
                env.REACT_APP_SYNC_TRANSPORT || 'signalr'
            ),
            'process.env.REACT_APP_BACKEND_URL': JSON.stringify(
                env.REACT_APP_BACKEND_URL || ''
            ),
            'process.env.REACT_APP_EXECUTION_ENDPOINT': JSON.stringify(
                env.REACT_APP_EXECUTION_ENDPOINT || '/api/execute'
            ),
            'process.env.NODE_ENV': JSON.stringify(mode),
        },
        optimizeDeps: {
            esbuildOptions: {
                loader: {
                    '.js': 'jsx',
                },
            },
        },
        server: {
            port: 3000,
            watch: {
                // Chokidar v4 (Vite 6) ignores glob strings; use RegExp matchers for Windows/POSIX paths.
                ignored: [
                    /[\\/]\.vs([\\/]|$)/,
                    /[\\/]bin([\\/]|$)/,
                    /[\\/]obj([\\/]|$)/,
                    /[\\/]obj-diag([\\/]|$)/,
                    /[\\/]services([\\/]|$)/,
                    /[\\/]shared([\\/]|$)/,
                    /[\\/]SyncDev\.AppHost([\\/]|$)/,
                    /[\\/]\.git([\\/]|$)/,
                ],
            },
            proxy: {
                '/api': 'http://localhost:5001',
                '/hubs': {
                    target: 'http://localhost:5001',
                    ws: true,
                },
                '/mcp': 'http://localhost:5001',
                '/health': 'http://localhost:5001',
            },
        },
        build: {
            outDir: 'services/SyncDev.Gateway/wwwroot',
            emptyOutDir: true,
        },
        resolve: {
            alias: {
                'react/jsx-runtime': 'react/jsx-runtime.js',
            },
        },
        test: {
            environment: 'jsdom',
            globals: true,
            setupFiles: './src/setupTests.js',
            include: ['src/**/*.test.js'],
            server: {
                deps: {
                    inline: [/@radix-ui/],
                },
            },
        },
    };
});

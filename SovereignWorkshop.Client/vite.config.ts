import { defineConfig, loadEnv } from 'vite'
import react from '@vitejs/plugin-react'
import importMetaUrlPlugin from '@codingame/esbuild-import-meta-url-plugin'

// https://vitejs.dev/config/
export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), '');
  const target = env.VITE_API_BASE_URL || 'http://127.0.0.1:5275';

  return {
    plugins: [react()],
    resolve: {
      // Prevents multiple conflicting instances of 'vscode' being bundled
      dedupe: ['vscode'],
    },
    optimizeDeps: {
      esbuildOptions: {
        plugins: [
          importMetaUrlPlugin
        ]
      }
    },
    worker: {
      // Required for Monaco workers to compile correctly as ES Modules
      format: 'es'
    },
    server: {
      port: 5173,
      proxy: {
        '/api': {
          target: target,
          changeOrigin: true,
          secure: false,
        },
        '/hubs': {
          target: target,
          ws: true,
          changeOrigin: true,
          secure: false,
        },
        '/mcp': {
          target: target,
          changeOrigin: true,
          secure: false,
        },
        '/lsp': {
          target: target,
          ws: true,
          changeOrigin: true,
          secure: false,
        },
      },
    },
  }
})
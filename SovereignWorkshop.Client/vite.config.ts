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
      dedupe: ['vscode', 'monaco-editor'],
    },
    /*
    build: {
      chunkSizeWarningLimit: 2000, 
      rollupOptions: {
        output: {
          manualChunks(id) {
            if (id.includes('@codingame') || id.includes('monaco-editor') || id.includes('vscode')) {
              return 'monaco-vscode';
            }
            if (id.includes('pixi') || id.includes('cubism') || id.includes('live2d')) {
              return 'graphics-live2d';
            }
            if (id.includes('node_modules')) {
              return 'vendor';
            }
          }
        }
      }
    },
    */
    optimizeDeps: {
      // Bypasses the esbuild pre-bundler for this specific package,
      // letting Vite's native runtime handle the '?esm' worker query.
      exclude: ['@vscode/diff'],
      esbuildOptions: {
        plugins: [importMetaUrlPlugin]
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

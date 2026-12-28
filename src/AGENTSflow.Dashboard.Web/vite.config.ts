import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';

export default defineConfig({
  plugins: [react()],
  build: {
    rollupOptions: {
      output: {
        manualChunks(id) {
          if (!id.includes('node_modules')) return undefined;
          if (id.includes('@microsoft/signalr')) return 'vendor-signalr';
          if (
            id.includes('@fluentui/') ||
            id.includes('@griffel/') ||
            id.includes('@floating-ui/') ||
            id.includes('tabster')
          ) {
            return 'vendor-fluent';
          }
          if (
            id.includes('/react/') ||
            id.includes('/react-dom/') ||
            id.includes('/scheduler/') ||
            id.includes('\\react\\') ||
            id.includes('\\react-dom\\') ||
            id.includes('\\scheduler\\')
          ) {
            return 'vendor-react';
          }
          return undefined;
        }
      }
    }
  },
  server: {
    host: '127.0.0.1',
    port: 5173,
    strictPort: true,
    proxy: {
      '/api': 'http://127.0.0.1:5179',
      '/hubs': {
        target: 'http://127.0.0.1:5179',
        ws: true
      }
    }
  },
  test: {
    environment: 'jsdom',
    globals: true,
    setupFiles: './src/test/setup.ts',
    testTimeout: 15000
  }
});

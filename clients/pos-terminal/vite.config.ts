import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

export default defineConfig({
  plugins: [react()],
  server: {
    host: true,
    port: 3002,
    proxy: {
      '/hubs': {
        target: 'http://127.0.0.1:5002',
        ws: true,
        changeOrigin: true
      },
      '/api/fiscal': {
        target: 'http://127.0.0.1:5003',
        changeOrigin: true
      },
      '/api/orders': {
        target: 'http://127.0.0.1:5002',
        changeOrigin: true
      }
    }
  }
});

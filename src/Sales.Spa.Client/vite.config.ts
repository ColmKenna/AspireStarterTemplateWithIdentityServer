import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

export default defineConfig({
  plugins: [react()],
  server: {
    port: Number(process.env.PORT ?? 7224),
    strictPort: true,
    host: 'localhost'
  },
  build: {
    outDir: '../Sales.Spa.Bff/wwwroot',
    emptyOutDir: true
  }
});

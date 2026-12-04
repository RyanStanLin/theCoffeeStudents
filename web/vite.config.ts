import { defineConfig } from 'vite';

export default defineConfig({
  build: {
    outDir: '../wwwroot',
    emptyOutDir: true,
  },
  esbuild: { jsx: 'automatic' },
});

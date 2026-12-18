import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// base './' = 相対パス。仮想ホスト(https://trace.example/)でも、将来のブラウザ用の入口でも同じ成果物を使う
export default defineConfig({
  base: './',
  plugins: [react()],
  build: { outDir: '../wwwroot-react', emptyOutDir: true, chunkSizeWarningLimit: 4000 },
});

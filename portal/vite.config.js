import { defineConfig } from 'vite';
import tailwindcss from '@tailwindcss/vite';

export default defineConfig({
  base: '/portal/',
  plugins: [tailwindcss()],
  server: { proxy: {
    '/api': process.env.BLOTTERSYNC_API ?? 'http://localhost:5180',
  } },
  build: { outDir: '../net8/BlotterSync/wwwroot/portal', emptyOutDir: true },
});

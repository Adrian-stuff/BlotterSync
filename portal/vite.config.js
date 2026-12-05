import { defineConfig } from 'vite';
import tailwindcss from '@tailwindcss/vite';

export default defineConfig({
  base: process.env.BLOTTERSYNC_PORTAL_BASE ?? '/portal/',
  plugins: [tailwindcss()],
  server: { proxy: Object.fromEntries(['/api', '/dashboard.html', '/react'].map(path =>
    [path, process.env.BLOTTERSYNC_API ?? 'http://localhost:5180'])) },
  build: { outDir: '../net8/BlotterSync/wwwroot/portal', emptyOutDir: true },
});

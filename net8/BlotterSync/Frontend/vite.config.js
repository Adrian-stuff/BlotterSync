import { fileURLToPath } from "node:url";
import { defineConfig } from "vite";
import tailwindcss from "@tailwindcss/vite";

export default defineConfig({
  base: "/react/",
  plugins: [tailwindcss()],
  build: {
    outDir: fileURLToPath(new URL("../wwwroot/react", import.meta.url)),
    emptyOutDir: true,
    cssCodeSplit: false,
    rollupOptions: {
      input: { main: fileURLToPath(new URL("./main.jsx", import.meta.url)) },
      output: {
        entryFileNames: "[name].js",
        assetFileNames: asset => asset.names.some(name => name.endsWith(".css")) ? "main.css" : "[name][extname]",
      },
    },
  },
});

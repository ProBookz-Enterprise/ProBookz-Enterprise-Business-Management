import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// In development the API runs on https://localhost:7080 (see api/src/ProBookz.Api/Properties/launchSettings.json).
// Set PROBOOKZ_API=http://localhost:5080 to use the plain-http API (no dev certificate needed).
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: { "/api": { target: process.env.PROBOOKZ_API ?? "https://localhost:7080", changeOrigin: true, secure: false } },
  },
});

import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// Set API_URL when the API does not run at its usual address.
const api = process.env.API_URL ?? 'http://localhost:8080';

export default defineConfig({
  plugins: [react()],
  server: {
    // The API's own paths. The pages use "/" and "/inbox/...", so they never collide.
    proxy: Object.fromEntries(
      ['/tickets', '/messages', '/agent-runs', '/proposed-actions'].map(path => [path, api])),
  },
  test: { environment: 'jsdom' },
});

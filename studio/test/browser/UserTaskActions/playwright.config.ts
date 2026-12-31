import { defineConfig } from '@playwright/test';

// Black-box suite: it starts nothing. Point it at a running Core and Studio (see README.md).
const studioUrl = process.env.USER_TASK_E2E_STUDIO_URL;
const backendUrl = process.env.USER_TASK_E2E_BACKEND_URL;

export default defineConfig({
  testDir: '.',
  testMatch: 'user-task-actions.spec.ts',
  timeout: 90_000,
  expect: { timeout: 10_000 },
  fullyParallel: false,
  workers: 1,
  retries: 0,
  reporter: 'list',
  preserveOutput: 'failures-only',
  use: {
    baseURL: studioUrl && backendUrl ? studioUrl : 'http://127.0.0.1:9',
    browserName: 'chromium',
    viewport: { width: 1440, height: 900 },
    ignoreHTTPSErrors: true,
    trace: 'off',
    video: 'off',
    screenshot: 'off',
    serviceWorkers: 'block'
  }
});

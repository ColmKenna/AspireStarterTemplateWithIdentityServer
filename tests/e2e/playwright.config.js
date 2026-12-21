const { defineConfig } = require('@playwright/test');

module.exports = defineConfig({
  testDir: '.',
  testMatch: process.env.Samples__Enabled?.toLowerCase() === 'false' ? 'identity-only.spec.js' : 'starter.spec.js',
  workers: 1,
  timeout: 60000,
  expect: { timeout: 15000 },
  use: { baseURL: 'https://localhost:7203', actionTimeout: 15000 }
});

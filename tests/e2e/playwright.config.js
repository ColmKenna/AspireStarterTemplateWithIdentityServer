const { defineConfig } = require('@playwright/test');

let testMatch = ['identity-only.spec.js', 'registration.spec.js'];
// samples:begin
if (process.env.Samples__Enabled?.toLowerCase() !== 'false') testMatch = ['starter.spec.js', 'registration.spec.js'];
// samples:end

module.exports = defineConfig({
  testDir: '.',
  testMatch,
  workers: 1,
  timeout: 60000,
  expect: { timeout: 15000 },
  use: {
    // samples:begin
    baseURL: 'https://localhost:7203',
    // samples:end
    actionTimeout: 15000
  }
});

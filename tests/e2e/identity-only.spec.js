const { test, expect } = require('@playwright/test');
const { identity, authenticate } = require('./auth');

test('a fresh identity-only instance has an administrator and no sample users or clients', async ({ page }) => {
  await page.goto(identity + '/Admin/Users');
  await authenticate(page, true);
  await expect(page.getByRole('link', { name: 'System Administrator', exact: true })).toBeVisible();
  await expect(page.locator('.user-title-link')).toHaveCount(1);
  await page.goto(identity + '/Admin/Clients');
  await expect(page.getByText('No clients found.', { exact: true })).toBeVisible();
});

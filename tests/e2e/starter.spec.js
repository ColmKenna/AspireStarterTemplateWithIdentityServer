const { test, expect } = require('@playwright/test');

const identity = 'https://localhost:7201';
const customer = 'testuser@sales.local';

async function authenticate(page, admin = false) {
  const key = admin ? 'E2E_ADMIN_PASSWORD' : 'E2E_USER_PASSWORD';
  if (!process.env[key]) throw new Error('Set ' + key + ' to the development seed password.');
  await expect(page).toHaveURL(url => url.origin === identity && url.pathname.toLowerCase() === '/account/login');
  await page.getByLabel('Username').fill(admin ? 'admin@sales.local' : customer);
  await page.getByLabel('Password').fill(process.env[key]);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

async function signIn(page) {
  await page.goto('/');
  await page.getByRole('link', { name: 'Sign in' }).click();
  await authenticate(page);
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
}

test('signing out ends the web session and requires fresh credentials', async ({ page }) => {
  await signIn(page);
  await page.getByRole('button', { name: 'Sign out' }).click();
  const confirm = page.getByRole('button', { name: 'Yes, Sign out' });
  const back = page.getByRole('link', { name: 'Return to application' });
  await expect(confirm.or(back)).toBeVisible();
  if (await confirm.isVisible()) await confirm.click();
  await back.click();
  await page.getByRole('link', { name: 'Sign in' }).click();
  await expect(page.getByLabel('Username')).toBeVisible();
});

test('an administrator can open the seeded customer record', async ({ page }) => {
  await page.goto(identity + '/Admin/Users');
  await authenticate(page, true);
  await page.getByRole('link', { name: 'Test User', exact: true }).click();
  await expect(page).toHaveURL(/\/Admin\/Users\/Details/i);
  await expect(page.getByText(customer, { exact: true }).first()).toBeVisible();
});

test('a customer can place an order and see it after reloading', async ({ page }) => {
  await signIn(page);
  await page.getByRole('link', { name: 'Orders' }).click();
  const item = page.getByLabel('Catalog Item');
  await item.selectOption({ index: 0 });
  await expect(item.locator('option:checked')).toContainText('Sales Starter Pack');
  await page.getByLabel('Quantity').fill('2');
  await page.getByRole('button', { name: 'Create Order' }).click();
  await expect(page.getByRole('status')).toContainText('created for Sales Starter Pack');
  await page.goto('/Orders');
  const latest = page.getByRole('table', { name: 'Your Orders' }).locator('tbody tr').first();
  await expect(latest.getByRole('cell').nth(0)).toHaveText('Sales Starter Pack');
  await expect(latest.getByRole('cell').nth(1)).toHaveText('2');
});

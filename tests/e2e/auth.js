const { expect } = require('@playwright/test');

const identity = 'https://localhost:7201';
const customer = 'testuser@example.com';

async function authenticate(page, admin = false) {
  const key = admin ? 'E2E_ADMIN_PASSWORD' : 'E2E_USER_PASSWORD';
  if (!process.env[key]) throw new Error('Set ' + key + ' to the development seed password.');
  await expect(page).toHaveURL(url => url.origin === identity && url.pathname.toLowerCase() === '/account/login');
  await page.getByLabel('Username').fill(admin ? 'admin@example.com' : customer);
  await page.getByLabel('Password').fill(process.env[key]);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

module.exports = { identity, customer, authenticate };

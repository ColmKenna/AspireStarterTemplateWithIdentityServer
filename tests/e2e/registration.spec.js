const { createHmac, randomUUID } = require('node:crypto');
const { test, expect } = require('@playwright/test');
const { identity } = require('./auth');

const mailbox = 'http://localhost:8025';
const password = 'Browser123!';

/** Waits for an email in the development mailbox and returns its last link. */
async function linkFromEmail(request, address, subject) {
  let link;
  await expect(async () => {
    const query = encodeURIComponent(`to:"${address}" subject:"${subject}"`);
    const { messages } = await (await request.get(`${mailbox}/api/v1/search?query=${query}`)).json();
    expect(messages.length).toBe(1);
    const { Text } = await (await request.get(`${mailbox}/api/v1/message/${messages[0].ID}`)).json();
    link = Text.match(/https:\/\/\S+/g).at(-1);
  }).toPass();
  return link;
}

/** The code an authenticator app would show (RFC 6238). */
function totp(key) {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  const bits = [...key.replaceAll(' ', '').toUpperCase()]
    .map(letter => alphabet.indexOf(letter).toString(2).padStart(5, '0')).join('');
  const secret = Buffer.from(bits.match(/.{8}/g).map(byte => parseInt(byte, 2)));
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(Date.now() / 30000)));
  const hash = createHmac('sha1', secret).update(counter).digest();
  const value = hash.readUInt32BE(hash.at(-1) & 0xf) & 0x7fffffff;
  return String(value % 1000000).padStart(6, '0');
}

async function signIn(page, address, secret) {
  await page.goto(identity + '/Account/Login');
  await page.getByLabel('Username').fill(address);
  await page.getByLabel('Password').fill(secret);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

test('a visitor can register, reset the password and turn on two-factor sign-in', async ({ page, request }) => {
  const address = `visitor-${randomUUID()}@example.com`;

  await page.goto(identity + '/Account/Login');
  await page.getByRole('link', { name: 'Create an account' }).click();
  await page.getByLabel('Email').fill(address);
  await page.getByLabel('Password', { exact: false }).first().fill(password);
  await page.getByLabel('Confirm password').fill(password);
  await page.getByRole('button', { name: 'Create account' }).click();
  await expect(page.getByRole('heading', { name: 'Check your email' })).toBeVisible();

  await page.goto(await linkFromEmail(request, address, 'Confirm'));
  await page.getByRole('button', { name: 'Confirm email address' }).click();
  await expect(page.getByRole('heading', { name: 'Email address confirmed' })).toBeVisible();

  await page.goto(identity + '/Account/ForgotPassword');
  await page.getByLabel('Email').fill(address);
  await page.getByRole('button', { name: 'Send link' }).click();
  await page.goto(await linkFromEmail(request, address, 'Reset'));
  const newPassword = password + '2';
  await page.getByLabel('New password', { exact: true }).fill(newPassword);
  await page.getByLabel('Confirm new password').fill(newPassword);
  await page.getByRole('button', { name: 'Change password' }).click();
  await expect(page.getByRole('heading', { name: 'Password changed' })).toBeVisible();

  await signIn(page, address, newPassword);
  await expect(page.getByRole('heading', { name: 'Your account' })).toBeVisible();
  await page.getByRole('link', { name: 'Turn on two-factor sign-in' }).click();
  await expect(page.getByRole('img', { name: /QR code/ })).toBeVisible();
  const key = await page.locator('p.form-text code').textContent();
  await page.getByLabel('6-digit code').fill(totp(key));
  await page.getByRole('button', { name: 'Turn on' }).click();
  await expect(page.locator('.recovery-codes li')).toHaveCount(10);
  await page.getByRole('link', { name: 'I have saved them' }).click();
  await page.getByRole('button', { name: 'Sign out' }).click();

  await signIn(page, address, newPassword);
  await page.getByLabel('Code').fill(totp(key));
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByText('You have 10 recovery codes left')).toBeVisible();
});

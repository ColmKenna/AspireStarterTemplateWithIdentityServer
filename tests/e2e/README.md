# Browser tests

Run the development AppHost with a trusted localhost certificate. Use a disposable development
instance, because these tests sign in with the seeded accounts.

From this directory, install the locked dependencies and browser with Node 24:

```pwsh
npm ci
npx playwright install chromium --only-shell
```

Set `E2E_ADMIN_PASSWORD` in the test process to the value of `Parameters:seed-sysadmin-password`,
then run `npm test`. The suite expects IdentityServer on https://localhost:7201. Credentials are only
filled on the local identity login page.

`registration.spec.js` creates an account, resets its password and turns on two-factor sign-in. It reads the
emails from the development mailbox on http://localhost:8025, and each run leaves one new user behind.

`identity-only.spec.js` needs a fresh database. It checks that the administrator is the only user and
that no clients were seeded.

<!-- samples:begin -->
## With the sample applications

By default the tests cover the sample applications in `starter.spec.js`. Also set `E2E_USER_PASSWORD`
to the value of `Parameters:seed-test-user-password`. The Razor app must be on https://localhost:7203.
These tests inspect the customer account as administrator and create an order.

To run the identity-only suite instead, start AppHost with `Samples:Enabled=false` and set
`Samples__Enabled=false` in the test environment.
<!-- samples:end -->

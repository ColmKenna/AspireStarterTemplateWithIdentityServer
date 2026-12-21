# Browser tests

Run the development AppHost with the sample applications enabled and a trusted localhost
certificate. Use a disposable development instance. These tests sign in with the default
seeded accounts, inspect the customer account as administrator and create an in-memory order.

From this directory, install the locked dependencies and browser with Node 24:

```pwsh
npm ci
npx playwright install chromium --only-shell
```

Set `E2E_USER_PASSWORD` and `E2E_ADMIN_PASSWORD` in the test process to the values of
`Parameters:seed-test-user-password` and `Parameters:seed-sysadmin-password` respectively.
Run `npm test`. The suite expects IdentityServer on https://localhost:7201 and the Razor
app on https://localhost:7203. Credentials are only filled on the local identity login page.

For a fresh identity-only database, start AppHost with `Samples:Enabled=false` and set
`Samples__Enabled=false` in the test environment. Only `E2E_ADMIN_PASSWORD` is needed.
This suite checks that the administrator is the only user and that no clients were seeded.

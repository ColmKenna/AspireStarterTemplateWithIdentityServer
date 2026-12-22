# Browser tests

These Playwright tests use the running application the way a person would. They sign in with the accounts
created in Development and add data, so run them against a local copy you don't mind changing.

## Run them

1. Set the passwords and start the application, as described in [Run it locally](../../README.md#run-it-locally).
   Wait until `https://localhost:7201/Admin` opens.

2. In a second terminal, go to this folder and install the tests and their browser. Use Node.js 24.

   ```pwsh
   cd tests/e2e
   npm ci
   npx playwright install chromium --only-shell
   ```

3. Give the tests the same password you stored in the AppHost's user secrets.

   ```pwsh
   $env:E2E_ADMIN_PASSWORD = "<your seed-sysadmin-password>"
   ```

<!-- samples:begin -->
   The sample applications also need the test user's password:

   ```pwsh
   $env:E2E_USER_PASSWORD = "<your seed-test-user-password>"
   ```

<!-- samples:end -->
4. Run them.

   ```pwsh
   npm test
   ```

The addresses must be the default ones: `https://localhost:7201` for the identity server and
`http://localhost:8025` for the mailbox. The tests type passwords only on the local sign-in page.

## What they cover

| File | Checks | Notes |
|---|---|---|
| `registration.spec.js` | Registering, resetting a password and turning on two-factor sign-in | Leaves one new user behind each time |
| `identity-only.spec.js` | A new installation has one administrator and no clients | Needs an empty database, so run it before you add anything |
| `starter.spec.js` | Signing in and out of the sample web app, viewing a user and placing an order | Leaves one new order behind each time <!-- samples:line --> |

<!-- samples:begin -->
`npm test` runs `registration.spec.js` and `starter.spec.js`. If you started the application without the
samples, run `identity-only.spec.js` in place of `starter.spec.js`:

```pwsh
$env:Samples__Enabled = "false"
npm test
```

<!-- samples:end -->
To start again with an empty database, stop the application, find its volume with `docker volume ls`, and
delete it with `docker volume rm <name>`. This deletes all of your local data for the project.

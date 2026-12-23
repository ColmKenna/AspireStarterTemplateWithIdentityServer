# Duende IdentityServer with Admin Console

[![CI](../../actions/workflows/ci.yml/badge.svg)](../../actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

A sign-in server for your applications, with a web console to manage it. It runs **Duende IdentityServer 8** and **ASP.NET Core Identity** on .NET 11, stores its data in SQL Server, and starts locally with one command through .NET Aspire.

You get:

- sign-in, registration, password reset, two-factor sign-in and external providers;
- an admin console at `/Admin` for clients, APIs, scopes, users, roles, sessions and audit logs;
- unit, integration and browser tests.

<!-- template:begin -->
**This repository is a template.** Copy it, run one script to give it your project's name, and build on the result. Begin with [Start a new project](#start-a-new-project).

<!-- template:end -->
<!-- samples:begin -->
It also includes sample applications that sign in through the server: a Web API (`Sales.Api`), a Razor Pages web app (`Sales.Web`), and a React app behind a Backend-for-Frontend (`Sales.Spa.Bff`). You can [remove them](#remove-the-sample-applications).
<!-- samples:end -->

> [!IMPORTANT]
> Duende IdentityServer is a commercial product. It is free for development and testing, but production use usually needs a paid license. See [License](#license).

## Contents

- [Prerequisites](#prerequisites)
  <!-- template:begin -->
- [Start a new project](#start-a-new-project)
  <!-- template:end -->
- [Run it locally](#run-it-locally)
- [Make it yours](#make-it-yours)
- [Connect your own application](#connect-your-own-application)
- [Remove the sample applications](#remove-the-sample-applications) <!-- samples:line -->
- [Change the database](#change-the-database)
- [Deploy](#deploy)
- [Test](#test)
- [Settings](#settings)
- [How it is built](#how-it-is-built)
- [Features](#features)
- [License](#license)

---

## Prerequisites

| Tool | Needed for |
|---|---|
| [.NET 11 SDK](https://dotnet.microsoft.com/download), 11.0.100 or later | Everything |
| [Docker](https://www.docker.com/), running | The local SQL Server and mail server, and the integration tests |
| [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell) (`pwsh`) | The scripts in `scripts/` |
| Node.js 24.24.0 | Front-end and browser tests |

<!-- samples:begin -->
The React sample needs Node.js to run too.

<!-- samples:end -->
The commands below are written for PowerShell and run from the repository root.

Trust the local HTTPS certificate once on each machine:

```pwsh
dotnet dev-certs https --trust
```

---

<!-- template:begin -->
## Start a new project

Do this before you write any code of your own. The examples create a project called `MyCompany.Identity`.

### Step 1: Copy the template

If this repository's GitHub page has a **Use this template** button, use it to create your repository, then clone that one. Otherwise, clone this repository and point it at an empty one of your own:

```pwsh
git clone <this-repository-url> MyCompany.Identity
cd MyCompany.Identity
git remote set-url origin <your-repository-url>
```

<!-- samples:begin -->
### Step 2: Remove the sample applications, if you don't want them

Keep them if you want a working example of an API, a web app or a React app that signs in. Otherwise:

```pwsh
pwsh -File ./scripts/remove-samples.ps1
git add -A
git commit -m "Remove the sample applications"
```

You can also do this later.

<!-- samples:end -->
### Step 3: Rename the projects

See what would change, then apply it:

```pwsh
pwsh -File ./scripts/rename-template.ps1 -NewPrefix "MyCompany.Identity" -Preview
pwsh -File ./scripts/rename-template.ps1 -NewPrefix "MyCompany.Identity"
git add -A
git commit -m "Rename the projects"
```

- The name must be a valid C# namespace: letters, digits, underscores and dots, but no hyphens.
- You can run the script only once on each copy.
- Both scripts stop if you have uncommitted changes, so commit after each one.

The script:

| Changes | To |
|---|---|
| Projects, namespaces, folders, solution file and CI | `MyCompany.Identity`, `MyCompany.Identity.Admin.Services` and so on |
| Name shown on pages and in emails | "MyCompany Identity" |
| User secrets and the local SQL Server data volume | New ones, so projects made from this template don't share secrets or data |
| Sample applications, if you kept them | `MyCompany.Identity.Api`, with client IDs such as `mycompany-identity-web` <!-- samples:line --> |
| This README and the CI workflow | Your project's names. Parts that apply only to the template are removed, including this section |

`AppHost`, `ServiceDefaults` and the database names stay the same. The existing database migrations are kept.

**To run two projects at the same time**, give one of them different ports. Add `-HttpsPort 7301` to move the identity server and everything that refers to it. Change the other ports by hand: the mail server (8025) and any sample applications (7202 to 7204) in `src/AppHost/AppHost.cs`, and the ones in each `Properties/launchSettings.json`, which include the Aspire dashboard.

### Step 4: Check that it works

```pwsh
dotnet build MyCompany.Identity.slnx
dotnet test MyCompany.Identity.slnx
```

Then continue with [Run it locally](#run-it-locally).

---

<!-- template:end -->
## Run it locally

### 1. Set the passwords

Nothing has a built-in password. Choose your own and store them as user secrets, which stay outside the repository:

```pwsh
dotnet user-secrets set "Parameters:sql-password"           "<SQL Server password>"    --project src/AppHost
dotnet user-secrets set "Parameters:seed-sysadmin-password" "<administrator password>" --project src/AppHost
```

Use at least 8 characters with upper-case and lower-case letters, a digit and a symbol. SQL Server and the identity server both reject weaker ones.

<!-- samples:begin -->
The sample applications need three more:

```pwsh
dotnet user-secrets set "Parameters:razor-client-secret"     "<any random text>"      --project src/AppHost
dotnet user-secrets set "Parameters:spa-bff-client-secret"   "<any random text>"      --project src/AppHost
dotnet user-secrets set "Parameters:seed-test-user-password" "<test user's password>" --project src/AppHost
```

To start without the samples, skip these and add `-- --Samples:Enabled=false` to the command in the next step. To make that permanent, set `Samples:Enabled` to `false` in the same user secrets.

<!-- samples:end -->
### 2. Start it

```pwsh
dotnet run --project src/AppHost
```

This starts SQL Server and a mail server in Docker, creates the databases, and starts the identity server. The first run takes longer because it downloads the container images. You don't need to install the Aspire CLI.

The console prints a link to the **Aspire dashboard**, which shows the logs and status of each part.

Press Ctrl+C to stop. SQL Server takes about 15 seconds to shut down. Wait for that before you start again, because an early restart can leave the identity server unable to start.

### 3. Open it

| What | Address |
|---|---|
| Admin console | `https://localhost:7201/Admin` |
| OpenID Connect discovery document | `https://localhost:7201/.well-known/openid-configuration` |
| Sample API | `https://localhost:7202/api/v1/catalog/items` <!-- samples:line --> |
| Sample web app | `https://localhost:7203` <!-- samples:line --> |
| Sample React app | `https://localhost:7204` <!-- samples:line --> |
| Mailbox: every email the server sends arrives here, and none are delivered | `http://localhost:8025` |
| Aspire dashboard | `https://localhost:17256` (use the link from the console, which signs you in) |

### 4. Sign in

| Account | User name | Password |
|---|---|---|
| Administrator | `admin@example.com` | Your `seed-sysadmin-password` |
| Test user, with no special rights | `testuser@example.com` | Your `seed-test-user-password` <!-- samples:line --> |

These accounts are created only in Development, and only if they don't exist yet. Changing a password in user secrets later doesn't change an existing account.

---

## Make it yours

| To change | Edit |
|---|---|
| The name on pages, in emails and in authenticator apps | `Accounts:ApplicationName` in `src/IdentityServerProject/appsettings.json` |
| Colours and layout | `shared.css`, `public.css` (sign-in pages) and `admin.css` in `src/IdentityServerProject/wwwroot/css` |
| The "id" logo | `brand-icon` in `_AuthCardHeader.cshtml` and `_AdminLayout.cshtml`, in `src/IdentityServerProject/Pages/Shared` |
| Registration, email and external sign-in | [Accounts, email and external sign-in](#accounts-email-and-external-sign-in) |
| The title and introduction of this README | The top of this file |
| The license | `LICENSE`. Choose one for your own code, and keep the MIT notice for the code that came from the template |

---

## Connect your own application

### Register a web application

**In the admin console:** open **Clients**, choose **New client**, and pick the kind of application: web application, single-page app with a backend (BFF), single-page app in the browser, or machine to machine. Any client secret is shown only once.

**For local development**, let the AppHost register it, so that every developer gets it automatically. In `src/AppHost/AppHost.cs`, before `builder.Build()`:

```csharp
var myAppSecret = builder.AddParameter("my-app-secret", true);

identityServer
    .WithEnvironment("Seed__Clients__my-app__DisplayName", "My app")
    .WithEnvironment("Seed__Clients__my-app__Uri", "https://localhost:7300")
    .WithEnvironment("Seed__Clients__my-app__Secret", myAppSecret);
```

Set `Parameters:my-app-secret` in the AppHost's user secrets, then use these values in your application:

| Setting | Value |
|---|---|
| Authority | `https://localhost:7201` |
| Client ID and secret | `my-app`, and the secret you set |
| Flow | Authorization code with PKCE |
| Redirect address | `https://localhost:7300/signin-oidc` |
| Address after signing out | `https://localhost:7300/signout-callback-oidc` |
| Scopes | `openid`, `profile`, `email`, `roles`, `api`, `offline_access` |

A client is added only if its ID isn't in the database yet. After that, change it in the admin console.

If the server refuses a sign-in request, for example because the redirect address is wrong, the browser shows an error page with an error code. In Development it also shows the reason. The server's log has the full details.

### Protect an API

Registering a client this way also creates an API scope called `api`, in an API resource called `api-resource`. To accept those tokens in an API, add the `Microsoft.AspNetCore.Authentication.JwtBearer` package and this:

```csharp
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = "https://localhost:7201";
        options.MapInboundClaims = false;
        options.TokenValidationParameters.ValidAudiences = ["api-resource"];
    });
```

To use names of your own, create them under **API Resources** and **API Scopes** in the admin console.

### Sign in on a device without a browser

A TV or a command-line tool can let its user sign in on a phone or computer instead:

1. In the admin console, create a client for it. Then choose **Manage flows & URIs** on the client's page, select only the `device_code` grant type, and clear **Require Client Secret**, because a device can't keep a secret.
2. The device sends its client ID and scopes to `/connect/deviceauthorization`. The answer contains a code, the address of the `/device` page, and a link to that page with the code filled in.
3. The device shows the code and the address, or the link as a QR code. The user opens it, signs in, and chooses **Allow** or **Deny**.
4. Meanwhile, the device asks `/connect/token` for its tokens every 5 seconds. The code works for 5 minutes.

<!-- samples:begin -->
### Learn from the samples

| To see how to | Look at |
|---|---|
| Sign in from a server-rendered app and call an API as the user | `src/Sales.Web`, `src/Shared/OidcClientAuthenticationExtensions.cs` |
| Keep tokens out of the browser for a React app | `src/Sales.Spa.Bff`, `src/Sales.Spa.Client` |
| Protect an API with scopes and roles | `src/Sales.Api/Program.cs`, `src/Sales.Api/Auth` |
| Give an API its own database | `src/Sales.Api/Data`, and `AddSalesSample` in `src/AppHost/AppHost.cs` |
| Page through results and handle duplicates | `CatalogStore.cs` and `OrderStore.cs` in `src/Sales.Api/Features` |
| Test an API on SQLite and SQL Server | `tests/unit/Sales.Api.UnitTests`, `tests/integration/Sales.Platform.IntegrationTests` |

---

## Remove the sample applications

This deletes the sample projects with their tests, settings and documentation. It works before or after the rename. Commit your work first:

```pwsh
pwsh -File ./scripts/remove-samples.ps1 -Preview
pwsh -File ./scripts/remove-samples.ps1
```

If you have already run the samples locally, their clients and test user stay in your development database. Delete them in the admin console.

<!-- samples:end -->
---

## Change the database

In Development, the server applies new migrations when it starts. After you change an entity, add a migration. The identity server has three database contexts, so name the one you changed:

```pwsh
dotnet tool restore
dotnet restore
dotnet ef migrations add <Name> --project src/IdentityServerProject --context ApplicationDbContext --output-dir Migrations/Application
```

| Context | Database | Folder | Holds |
|---|---|---|---|
| `ApplicationDbContext` | `IdentityDb` | `Migrations/Application` | Users, roles, audit log, Data Protection keys |
| `ConfigurationDbContext` | `IdentityConfigDb` | `Migrations/Configuration` | Clients, API resources, scopes |
| `PersistedGrantDbContext` | `IdentityOperationalDb` | `Migrations/Operational` | Authorization codes, refresh tokens, consent, signing keys |

Duende owns the last two, so they usually change only when you upgrade Duende.

<!-- samples:begin -->
The sample API has a single context, so its command is shorter:

```pwsh
dotnet ef migrations add <Name> --project src/Sales.Api
```

<!-- samples:end -->
> [!NOTE]
> **The database has to be SQL Server.** The registrations, the migrations and the local container are all specific to it. To use another database, you would change all three registrations and recreate every migration. Decide this before you build on the project.

---

## Deploy

Outside Development, the server doesn't create databases, accounts or clients, and it won't start until the required settings are in place. Follow these steps in order for a new environment.

### 1. Publish

```pwsh
dotnet publish src/IdentityServerProject -c Release -o artifacts/publish
```

### 2. Provide the settings

Use environment variables or your platform's secret store. **User secrets are not read outside Development.** In an environment variable, write `__` in place of `:`, as in `IdentityServer__IssuerUri`.

| Setting | Value |
|---|---|
| `ConnectionStrings:IdentityDb`<br>`ConnectionStrings:IdentityConfigDb`<br>`ConnectionStrings:IdentityOperationalDb` | One connection string for each database |
| `AllowedHosts` | Your public host name, such as `auth.example.com`. `*` is refused |
| `IdentityServer:IssuerUri` | Your public address, such as `https://auth.example.com` |
| `IdentityServer:SigningCertificatePath`<br>`IdentityServer:SigningCertificatePassword` | A `.pfx` certificate that signs tokens |
| `DataProtection:CertificatePath`<br>`DataProtection:CertificatePassword` | A second `.pfx` certificate, which encrypts stored keys |

Other settings are optional. See [Settings](#settings).

### 3. Create the databases

Build one migration program for each database, then run them against your server:

```pwsh
pwsh -File ./scripts/Create-MigrationBundles.ps1

./artifacts/migrations/identity      --connection "<IdentityDb connection string>"
./artifacts/migrations/configuration --connection "<IdentityConfigDb connection string>"
./artifacts/migrations/operational   --connection "<IdentityOperationalDb connection string>"
```

<!-- samples:begin -->
If you deploy the sample API, also run `./artifacts/migrations/ordering` with the `OrderingDb` connection string.

<!-- samples:end -->
- They run on the kind of system that built them. To build them for another kind, name it, for example `-RuntimeIdentifier linux-x64`.
- For Windows, their names end in `.exe`.
- The machine that runs them needs the .NET 11 runtime.
- Running them again is safe. Do so for each release, before you start the new version.

### 4. Create the first administrator

Run the published server once with `--bootstrap-admin`. It needs all the settings from step 2, plus these two:

```pwsh
$env:AdminBootstrap__Email    = "admin@your-company.example"
$env:AdminBootstrap__Password = "<a strong password>"

cd artifacts/publish
dotnet IdentityServerProject.dll --bootstrap-admin
```

The log says `Administrator account '…' successfully created`, and the program exits. Remove both settings afterwards.

If the account already exists, the command changes nothing. It can't be used to restore an administrator who was demoted.

### 5. Start the server and finish the setup

Start the server the usual way for your platform, sign in at `/Admin`, then:

1. Under **Identity Resources**, create `profile`, `email` and any others your applications ask for. `openid`, which every application needs, is already there.
2. Under **API Scopes** and **API Resources**, create the ones your APIs need.
3. Under **Clients**, register your applications.

### Behind a proxy or load balancer

If HTTPS ends at a proxy, set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` and have the proxy send `X-Forwarded-Proto` and `X-Forwarded-For`. Otherwise the server publishes `http://` addresses, and applications can't sign in. This setting trusts those headers from any sender, so make sure the server can be reached only through the proxy.

### Health checks

`/health` and `/alive` exist only in Development. Elsewhere, check that `/.well-known/openid-configuration` returns 200. Send your public host name in the `Host` header, because other names are refused.

### Before you go live

- [ ] Run one instance. The caches and the email queue are kept in memory, so changes made on one instance would reach the others late.
- [ ] Set your Duende license key as `options.LicenseKey` in `AddIdentityServer` in `Program.cs`. Read it from configuration rather than writing it in the code.
- [ ] Set up [email](#accounts-email-and-external-sign-in) if people should be able to reset a forgotten password.
- [ ] If registration is on, limit requests per visitor to `/Account/Register` and `/Account/ForgotPassword` at your proxy. The server limits only the number of emails to each address.
- [ ] If an application's back-channel logout address is on a private network, add its host to `IdentityServer:BackChannelLogout:AllowedHosts`.

---

## Test

```pwsh
# Everything
dotnet test Sales.slnx

# Unit tests only: fast, and no Docker needed
dotnet test tests/unit/IdentityServerProject.Admin.UnitTests

# Integration tests: the whole server, some of them on SQL Server in Docker
dotnet test tests/integration/IdentityServerProject.Admin.IntegrationTests
```

Without Docker running, the SQL Server tests fail rather than being skipped.

**Admin console scripts and components:**

```pwsh
cd src/IdentityServerProject
npm ci
npm run test:admin-ui
```

The console uses two components in `wwwroot/lib` that contain local accessibility fixes. If you upgrade one, keep the changes listed at the top of its file and run these tests.

<!-- samples:begin -->
**Sample applications:**

```pwsh
dotnet test tests/unit/Sales.Api.UnitTests
dotnet test tests/integration/Sales.Platform.IntegrationTests

cd src/Sales.Spa.Client
npm ci
npm run typecheck
npm test
npm run build
```

<!-- samples:end -->
**Browser tests** run against the started application. See [tests/e2e](tests/e2e/README.md).

CI runs all of these on each pull request, and also checks colour contrast. If a browser test fails, the run's **browser-tests** download contains a recording to open with `npx playwright show-trace`.

<!-- template:begin -->
### Test the template itself

Two scripts check that a new project made from the template works. Both use temporary copies of your latest commit, so commit your changes first.

```pwsh
# Renames copies, removes the samples and builds the results. CI runs this too.
pwsh -File scripts/tests/test-rename.ps1 -SkipTests

# Renames a copy, starts it and runs the browser tests.
pwsh -File scripts/tests/test-first-run.ps1
```

`test-first-run.ps1` also needs PowerShell 7.3 or later, Node.js, the default ports free, and the Aspire CLI 17.0.1 or later on your `PATH`. If yours is older, run `aspire update --self`.
<!-- samples:begin -->
Add `-IdentityOnly` to run it without the sample applications.
<!-- samples:end -->

<!-- template:end -->
---

## Settings

The identity server reads these from `src/IdentityServerProject/appsettings.json`, environment variables, and user secrets in Development. [Deploy](#deploy) lists the ones you must set outside Development.

### Accounts, email and external sign-in

```json
{
  "Accounts": {
    "ApplicationName": "Contoso",
    "AllowRegistration": true
  },
  "Email": {
    "Host": "smtp.example.com",
    "Port": 587,
    "Security": "StartTls",
    "Username": "<user name>",
    "Password": "<password>",
    "FromAddress": "accounts@example.com"
  },
  "ExternalProviders": {
    "contoso": {
      "DisplayName": "Contoso",
      "Authority": "https://login.contoso.example",
      "ClientId": "<client id>",
      "ClientSecret": "<client secret>"
    }
  }
}
```

- **`Accounts:AllowRegistration`** is off by default and needs an email server. The server won't start with registration on and no `Email:Host`. The AppHost turns it on locally and sends email to the local mailbox.
- **`Email:Security`** is `StartTls`, `Tls` or `None`. `None` is refused when there is a user name, because the password would be sent unencrypted.
- **Emails wait in memory** and are tried three times. Any still waiting when the server stops are lost, and the user has to ask for another.
- **External providers** can be any OpenID Connect provider. Give each one the redirect address `https://<your-host>/signin-<name>`, for example `https://auth.example.com/signin-contoso`.
- **External accounts are never linked by matching email address.** The user signs in first and links the account from `/Account/Manage`. A new account is created only when registration is on and the provider sends `email_verified` as true.

Keep passwords and client secrets in user secrets or your secret store, not in `appsettings.json`.

### Other settings

| Setting | Default | Purpose |
|---|---|---|
| `AdminConsole:DefaultPageSize` | 10 | Rows on each page of the admin lists |
| `IdentityServer:Caching:ClientStoreExpirationSeconds`<br>`…:ResourceStoreExpirationSeconds`<br>`…:CorsExpirationSeconds` | 900 | How long client, scope and CORS lookups are cached. Changes made in the console apply at once; changes made directly in the database wait for this |
| `IdentityServer:Caching:SecurityStampExpirationSeconds` | 60 | The same, for the check that ends a user's sessions |
| `IdentityServer:BackChannelLogout:TimeoutSeconds` | 10 | Time allowed for each sign-out notification, from 1 to 60 |
| `IdentityServer:BackChannelLogout:MaxConcurrency` | 8 | Sign-out notifications sent at once, from 1 to 32 |
| `IdentityServer:BackChannelLogout:AllowedHosts` | none | Private or local hosts that may receive sign-out notifications |
| `IdentityServer:TokenLifetimes:*` | 3600, 300, 300 | Access token, identity token and authorization code lifetimes in seconds, for clients the server adds in Development. Set other clients' lifetimes in the console |
| `Seed:*` | | Accounts and clients to add. Development only, and usually set by the AppHost |

The AppHost also reads `SqlServer:Port`, which gives the local SQL Server a fixed port so that you can connect other tools to it.

---

## How it is built

<!-- samples:begin -->
```text
                      +----------------------------------------+
                      |              .NET Aspire               |
                      |                (AppHost)               |
                      +---+---------------+---------------+----+
                          |               |               |
        +-----------------+               v               +------------------+
        v                       +--------------------+                       v
+---------------+               | IdentityServerHost |               +---------------+
|   Sales.Web   | -- OIDC --->  |  Duende IS8 +      | <--- OIDC --  | Sales.Spa.Bff |
| (Razor Pages) |               |  ASP.NET Identity  |               | (YARP + React)|
+-------+-------+               +---------+----------+               +-------+-------+
        |                                 |                                  |
        | Bearer                          |                                  | Bearer
        +------------------>  +-----------+------------+  <------------------+
                              |       Sales.Api        |
                              | (Modular Monolith API) |
                              |  Catalog  |   Orders   |
                              +-----------+------------+
                                          |
                                          v
                                    [ OrderingDb ]
```

<!-- samples:end -->
| Path | Contents |
|---|---|
| `src/IdentityServerProject` | The server: IdentityServer, the account pages and the admin console |
| `src/IdentityServerProject.Admin.Services` | The rules behind the admin console: validation, changes and audit. It doesn't reference the server's database context or user type; the server supplies adapters |
| `src/AppHost` | Starts everything locally with .NET Aspire |
| `src/ServiceDefaults` | Shared telemetry, health checks and security headers |
| `src/Sales.Api` | Sample API, with a folder for each feature: `Catalog` and `Orders` <!-- samples:line --> |
| `src/Sales.Web` | Sample Razor Pages app <!-- samples:line --> |
| `src/Sales.Spa.Bff`, `src/Sales.Spa.Client` | Sample React app and its backend <!-- samples:line --> |
| `src/Shared` | Sign-in setup shared by the sample apps <!-- samples:line --> |
| `tests/unit` | Tests that need no web server or database server |
| `tests/integration` | Tests that start the server or use SQL Server |
| `tests/e2e` | Browser tests |
| `scripts` | Migration programs and checks |

Package versions are set in `Directory.Packages.props`, and the SDK version in `global.json`.

---

## Features

### Account pages

- **Registration** (`/Account/Register`): a new user must open a link sent by email before they can sign in. The page answers the same way whether or not the address already has an account.
- **Forgotten password** (`/Account/ForgotPassword`): a reset link works once, for up to 3 hours, and ends the user's other sessions.
- **Two-factor sign-in** (`/Account/Manage`): any authenticator app, plus 10 single-use recovery codes. An administrator can turn it off for someone who has lost both, from **Users → Details**.
- **Consent** (`/consent`): users choose what an application may use. To ask them, open the client, choose **Configure token lifetimes**, and select **Require Consent**. The **Required** and **Emphasize** settings of each scope apply here.
- **Device sign-in** (`/device`): a user approves a TV or command-line tool by entering the code it shows. See [Sign in on a device without a browser](#sign-in-on-a-device-without-a-browser).

### Admin console

Only users in the `SysAdmin` role can open `/Admin`.

| Section | What you can do |
|---|---|
| **Clients** | Create, copy and edit applications: addresses, scopes, token lifetimes and secrets |
| **API Resources**, **API Scopes** | Define your APIs and the access that applications can ask for |
| **Identity Resources** | Define which user details applications can ask for. `openid` is protected |
| **Users**, **Roles** | Create users, reset passwords, assign roles and claims |
| **Persisted Grants** | Find and revoke refresh tokens, codes and consent |
| **Audit Log** | See who changed what, including failed attempts |
| **Diagnostics**, **Signing Keys** | Check the databases, signing keys and settings |

### Security

- **Closed by default.** A new page needs a signed-in user unless it says otherwise.
- **Changes apply at once.** When you reset a password or remove a role, the user's existing sessions end on their next request.
- **The last administrator is protected.** The console won't delete or demote them. A deleted or demoted administrator isn't recreated at startup outside Development.
- **No silent fallbacks.** Outside Development, the server won't start without its certificates, host name and issuer address, or with database migrations missing.
- **Sign-out reaches every application** that registered a front-channel or back-channel logout address. Back-channel notifications can't be sent to private addresses unless you allow them.
- **Expired tokens are deleted** every hour.

---

## License

The code in this repository is under the [MIT License](LICENSE).

**Duende IdentityServer is not covered by it.** It is a commercial product with its own license. It is free for development and testing, and for qualifying companies and open-source projects. Other production use needs a paid license. Read the [Duende licensing terms](https://duendesoftware.com/products/identityserver) before you deploy.

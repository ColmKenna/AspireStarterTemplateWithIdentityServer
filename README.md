# Duende IdentityServer with Admin Console Template

[![CI](https://github.com/ColmKenna/IdentityServerWithAdminTemplate/actions/workflows/ci.yml/badge.svg)](https://github.com/ColmKenna/IdentityServerWithAdminTemplate/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

A modern, production-ready **Duende IdentityServer** and **ASP.NET Core Identity** starter template for .NET 11, featuring a comprehensive, built-in **Admin Console UI** (`/Admin`), decoupled service architecture, and enterprise security defaults.

The template ships the identity host and its admin console.

<!-- samples:begin -->
It also includes sample applications that use them: a Web API (`Sales.Api`), a Razor Pages web app (`Sales.Web`), and a React + TypeScript SPA behind a YARP Backend-for-Frontend (`Sales.Spa.Bff`). [Delete them](#remove-the-sample-applications) if you only need the identity server.
<!-- samples:end -->

---

## 📑 Table of Contents

- [Overview & Architecture](#overview--architecture)
- [Key Features](#key-features)
  - [IdentityServer Host & Security](#identityserver-host--security)
  - [Admin Console UI](#admin-console-ui)
- [Project Structure](#project-structure)
- [Database Contexts](#database-contexts)
- [Prerequisites](#prerequisites)
- [Creating a New Instance from This Template](#creating-a-new-instance-from-this-template)
- [Getting Started](#getting-started)
  - [1. Configure User Secrets](#1-configure-user-secrets)
  - [2. Run the Solution (.NET Aspire)](#2-run-the-solution-net-aspire)
  - [3. Default Ports & Endpoints](#3-default-ports--endpoints)
  - [4. Development Seed Data](#4-development-seed-data)
- [Creating the First Administrator](#creating-the-first-administrator)
- [Database Migrations](#database-migrations)
- [Testing](#testing)
- [Configuration Reference](#configuration-reference)
- [Production Checklist](#production-checklist)
- [License](#license)

---

## Overview & Architecture

This solution provides a foundation for central authentication and authorization services:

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
- **IdentityServerProject**: The primary authentication host running Duende IdentityServer with ASP.NET Core Identity. Houses the Razor Pages UI for account workflows (Login, Logout, Access Denied) and the `/Admin` management console.
- **IdentityServerProject.Admin.Services**: A decoupled domain services library containing the business logic, validation, audit generation, and management operations for the admin console. It has no reference to the host's `DbContext` or user type; the host supplies adapters for the persistence ports it defines.
<!-- samples:begin -->
- **Sales.Api**: Public Web API hosting Catalog and Orders as feature folders (`Features/Catalog`, `Features/Orders`), with an `ICatalogItemLookup` seam so either slice can be extracted into a separate module or service later. Both store their data in `OrderingDb` through EF Core.
- **Sales.Web**: Public ASP.NET Core Razor Pages web app authenticating with OIDC (`sales-web`) and calling `Sales.Api` with automatic user access token relay.
- **Sales.Spa.Bff & Sales.Spa.Client**: Public React + TypeScript + Vite SPA hosted behind an ASP.NET Core YARP Backend-for-Frontend (`sales-spa-bff`), keeping OAuth tokens out of the browser.
<!-- samples:end -->
- **AppHost / ServiceDefaults**: .NET Aspire orchestration and shared service defaults (OpenTelemetry, health checks, resilience).

> [!NOTE]
> **SQL Server is a deliberate, load-bearing choice, not a default you can flip.** All three
> `DbContext` registrations use `UseSqlServer`, the committed migrations are SQL Server-specific,
> and the AppHost provisions a SQL Server container. Moving to PostgreSQL or another provider means
> changing those registrations *and* regenerating all three migration histories — the one
> substitution this template does not make cheap. Decide before you build on it.

---

## Key Features

### IdentityServer Host & Security

- **Duende IdentityServer 8 on .NET 11**: Fully configured OpenID Connect (OIDC) and OAuth 2.0 authorization server.
- **ASP.NET Core Identity Integration**: User account store with password hashing, account lockout, role management, and claim handling.
- **Enterprise Security Defaults**:
  - **Immediate Session Invalidation**: `SecurityStampValidatorOptions.ValidationInterval = TimeSpan.Zero` ensures credentials and tokens revoked in the admin console take effect on the next request.
  - **Configuration Store Caching with Immediate Admin Eviction**: Duende's `AddConfigurationStoreCache()` caches client, resource/scope, and CORS policy lookups in memory (explicitly configured under `IdentityServer:Caching`), while `/Admin` mutations evict affected entries immediately after commit. Operational grants and security stamps remain uncached. This targets single-instance deployments where IdentityServer and `/Admin` share one process; multi-instance deployments need either sticky routing with TTL tolerance or a distributed cache option for cross-node invalidation.
  - **Deny-by-Default Authorization**: A global fallback policy requires an authenticated user, so a page added outside the `/Admin` convention fails closed rather than being served anonymously. Anonymous routes state so explicitly.
  - **Signing Certificate Enforcement**: Outside Development the host refuses to start unless `IdentityServer:SigningCertificatePath` and its password are configured. There is no silent fallback to a developer signing key.
  - **ASP.NET Core Data Protection**: Keys persisted to EF Core (`ApplicationDbContext`), and encrypted at rest with a certificate that is likewise mandatory outside Development.
  - **No Administrator Resurrection**: Ordinary startup performs no administrator seeding, so an account deleted or demoted through the console stays that way across restarts. See [Creating the First Administrator](#creating-the-first-administrator).
  - **Complete Front-Channel Logout**: The post-logout page renders IdentityServer's `SignOutIFrameUrl`, so registered clients clear their own sessions before the user follows the validated return link.
  - **Operational Token Cleanup**: Expired authorization codes, refresh tokens, and reference tokens are purged on an interval rather than accumulating in `PersistedGrants` indefinitely.
  - **Defensive HTTP Headers**: Enforces `X-Content-Type-Options: nosniff`, `X-Frame-Options: SAMEORIGIN`, and `Referrer-Policy: strict-origin-when-cross-origin`.
  - **Production Startup Checks**: `IDatabaseSchemaReadinessValidator` validates that all migrations are in place prior to launching or seeding.
  - **Protected Administrator Guards**: Built-in protection prevents accidental deletion or demotion of the last active system administrator.

### Account Pages

- **Registration** (`/Account/Register`): off by default. A new user must open a link sent by email before they can sign in. The page answers in the same way whether or not the address already has an account.
- **Forgotten password** (`/Account/ForgotPassword`): available when an email server is configured. A reset link works once, for up to 3 hours, and ends the user's other sessions.
- **Two-factor sign-in** (`/Account/Manage`): any authenticator app, plus 10 single-use recovery codes. An administrator can turn it off for a user who has lost both from **Admin → Users → Details**.
- **External sign-in**: any OpenID Connect provider, added in configuration. See [Account Settings](#account-settings).

### Admin Console UI

The `/Admin` section is restricted to users in the `SysAdmin` role and provides a dashboard and management tools:

| Module | Description |
|---|---|
| **Clients** | Create and manage OAuth2/OIDC clients using presets (SPA, Web App, M2M, Blazor). Manage redirect/post-logout URIs, allowed scopes, grant types, token lifetimes, and secrets with secure one-time reveals. Supports client cloning. |
| **API Resources** | Register protected APIs, map associated user claims, and configure resource secrets. |
| **API Scopes** | Define granular authorization scopes and manage resource associations. |
| **Identity Resources** | Manage OIDC standard scopes (`openid`, `profile`, `email`, `roles`) with protection against editing built-in configurations. |
| **Users** | User search and pagination, profile editing, email confirmation toggles, password resets, role assignment, and custom claims. |
| **Roles** | Role creation and management with safeguards against modifying protected administrator roles. |
| **Persisted Grants** | Search, view, and revoke active authorization codes, refresh tokens, user consent grants, and reference tokens. |
| **Audit Logs** | Filterable, structured audit log tracking all security events, administrator mutations, outcomes, and failure reasons. |
| **Diagnostics** | Live status checks covering database connectivity, store health, signing credentials, and configuration warnings. |
| **Signing Keys** | View active and retired cryptographic signing keys. |

---

## Project Structure

```text
.
├── src/
│   ├── IdentityServerProject/               # Duende IdentityServer host & /Admin Razor Pages UI
│   ├── IdentityServerProject.Admin.Services/ # Domain services, validation & audit logic for Admin UI
│   ├── AppHost/                             # .NET Aspire AppHost orchestrator
│   └── ServiceDefaults/                     # Aspire service defaults (OTel, health checks, resilience)
├── tests/
│   ├── unit/
│   │   ├── IdentityServerProject.Admin.UnitTests/ # Page models, services and policies, with no host or database server
│   ├── integration/
│   │   ├── IdentityServerProject.Admin.IntegrationTests/ # Hosted app (WebApplicationFactory) and SQL Server (Testcontainers)
│   └── e2e/                                 # Browser tests against the running app
├── scripts/                             # Utility scripts (e.g. migration bundle generation)
├── aspire.config.json                   # Aspire tooling entry point (names the AppHost project)
├── Directory.Packages.props             # Central Package Management (CPM)
├── global.json                          # .NET SDK configuration
└── Sales.slnx                           # Solution definition
```

<!-- samples:begin -->
The sample applications add these projects:

```text
src/Sales.Api/                                  # Public Web API (Features/Catalog, Features/Orders)
src/Sales.Web/                                  # Public Razor Pages web application
src/Sales.Spa.Bff/                              # Public YARP Backend-for-Frontend for the SPA
src/Sales.Spa.Client/                           # React + TypeScript + Vite SPA
src/Shared/                                     # OIDC client setup compiled into the web hosts
tests/unit/Sales.Api.UnitTests/                 # Sample unit tests
tests/integration/Sales.Platform.IntegrationTests/ # Sample API, web and BFF integration tests
```
<!-- samples:end -->

---

## Database Contexts

The solution separates operational, configuration, and identity data across three distinct Entity Framework Core `DbContext` instances:

1. **`ApplicationDbContext`** (Database: `IdentityDb`):
   - ASP.NET Core Identity (Users, Roles, UserClaims, UserRoles, Logins, Tokens).
   - Administrative audit log entries (`AuditLogEntry`).
   - Bound secret reveal metadata (`SecretRevealRecord`).
   - ASP.NET Core Data Protection key repository (`DataProtectionKeys`).
2. **`ConfigurationDbContext`** (Database: `IdentityConfigDb`):
   - Duende IdentityServer configuration store (Clients, Identity Resources, API Resources, API Scopes).
3. **`PersistedGrantDbContext`** (Database: `IdentityOperationalDb`):
   - Duende IdentityServer operational store (Authorization codes, refresh tokens, reference tokens, user consent, signing keys).

<!-- samples:begin -->
The sample API adds `OrderingDbContext` (Database: `OrderingDb`) with catalog items and orders. Copy it
when you add a database for your own API:

| Part | File |
| :--- | :--- |
| Entities | `src/Sales.Api/Features/Catalog/CatalogItem.cs`, `src/Sales.Api/Features/Orders/Order.cs` |
| Context, column sizes and indexes | `src/Sales.Api/Data/OrderingDbContext.cs` |
| Queries, paging and duplicate handling | `src/Sales.Api/Features/Catalog/CatalogStore.cs`, `src/Sales.Api/Features/Orders/OrderStore.cs` |
| Migrating in Development and checking elsewhere | `src/Sales.Api/Data/OrderingDatabaseInitializer.cs` |
| Database resource and connection string | `AddSalesSample` in `src/AppHost/AppHost.cs` |
| Tests on SQLite and SQL Server | `tests/unit/Sales.Api.UnitTests`, `tests/integration/Sales.Platform.IntegrationTests/OrderingSqlServerTests.cs` |

After you change the model, add a migration from the repository root:

```pwsh
dotnet ef migrations add <Name> --project src/Sales.Api
```
<!-- samples:end -->

---

## Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download) (feature band `11.0.100` or later, per `global.json`)
- [Docker Desktop](https://www.docker.com/) or a compatible container runtime — required both for the .NET Aspire SQL Server container and for the SQL Server integration tests
- [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell) (`pwsh`) — required to run `scripts/rename-template.ps1` and `scripts/Create-MigrationBundles.ps1`. Pre-installed on GitHub Actions' `ubuntu-latest` runners; install locally with `dotnet tool install --global PowerShell` if `pwsh` is not already on your `PATH`.
- Node.js 24.24.0 is the tested version for the React SPA and admin UI tests. The SPA test dependencies require Node 22.22.2+ on 22.x, 24.15.0+ on 24.x, or 26+.

---

## Creating a New Instance from This Template

This repository is a **GitHub template**: use *Use this template* on GitHub, or clone it directly, then
re-brand the clone before writing any application code of your own.

```pwsh
git clone <your-new-repo-url> MyCompany.Identity
cd MyCompany.Identity

# Preview first — reports every change, writes nothing:
pwsh -File ./scripts/rename-template.ps1 -NewPrefix "MyCompany.Identity" -Preview

# Then apply it:
pwsh -File ./scripts/rename-template.ps1 -NewPrefix "MyCompany.Identity"
```

The script applies one prefix to the identity host, its admin services, the test projects and the
solution file. It updates project references, Razor namespaces and CI paths. `AppHost` and
`ServiceDefaults` keep their names. Pages and emails show the new name ("MyCompany Identity"). To
change it later, edit `Accounts:ApplicationName` in the identity host's `appsettings.json`.

<!-- samples:begin -->
The sample applications are rebranded too. With the prefix `MyCompany.Identity`, `Sales.Api` becomes
`MyCompany.Identity.Api`, the `sales-web` OAuth client and Aspire resource become
`mycompany-identity-web`, and page titles say "MyCompany Identity". A database seeded before the
rename keeps its old client registrations, but each renamed copy starts with a new database.
<!-- samples:end -->

Each instance gets a fresh
`UserSecretsId` in every project and its own named SQL Server data volume — so it can run
side by side with another instance generated from the same template without sharing secrets or
data. EF Core migration history is preserved rather than regenerated. See the script's own
`Get-Help ./scripts/rename-template.ps1 -Full` for the complete parameter reference, including
`-HttpsPort` for moving the identity server off port 7201. The sample application, launch-profile
HTTP and Aspire dashboard ports stay fixed, so change those too before running two instances at once.

After renaming: review the diff, then follow [Getting Started](#getting-started) below, substituting
your new prefix everywhere this README says `IdentityServerProject` — including the project paths
and the `.slnx` filename. `AppHost` and `ServiceDefaults` keep their names; they carry no
project-specific identity, so the rename script leaves them alone.

<!-- samples:begin -->
### Remove the sample applications

Delete the sample API, web app, SPA and BFF, along with their tests, configuration and documentation:

```pwsh
pwsh -File ./scripts/remove-samples.ps1 -Preview
pwsh -File ./scripts/remove-samples.ps1
```

Run it before or after the rename, from a clean working tree. The identity server, admin console and
their tests remain. To keep the samples but not start them, see
[Choose the applications to run](#choose-the-applications-to-run).
<!-- samples:end -->

---

## Getting Started

<!-- samples:begin -->
### Choose the applications to run

The default starts the full example, including the catalog and orders API, Razor site,
React client and BFF. For a reusable identity and administration host on its own, build
the identity solution filter and disable the sample applications in AppHost configuration.
From the repository root in PowerShell:

```pwsh
dotnet build IdentityOnly.slnf
dotnet user-secrets set "Parameters:sql-password" "<strong SQL password>" --project src/AppHost
dotnet user-secrets set "Parameters:seed-sysadmin-password" "<strong administrator password>" --project src/AppHost
dotnet run --project src/AppHost -- --Samples:Enabled=false
```

Open `https://localhost:7201/Admin` and sign in as `admin@example.com`. This mode needs
no Node installation or sample client credentials to run. The filter selects the identity
projects and their tests for builds. The AppHost setting controls which services start.
Set `Samples:Enabled` to `false` in AppHost user secrets to persist the choice.

On a new development database, identity-only mode seeds the administrator and role.
It leaves existing users, clients and resources untouched. Use a fresh instance to start
without previous example registrations. To run the full example, follow the steps below
with the setting omitted or set to `true`.

<!-- samples:end -->
### 1. Configure User Secrets

Before launching via Aspire, configure the required development secrets for `AppHost`:

```pwsh
Push-Location src/AppHost

dotnet user-secrets set "Parameters:sql-password"            "YourStrong@SA!Password"
dotnet user-secrets set "Parameters:seed-sysadmin-password"  "SysAdminPass123!"
Pop-Location
```

<!-- samples:begin -->
The sample applications need three more:

```pwsh
dotnet user-secrets set "Parameters:razor-client-secret"     "dev-secret-for-sales-web" --project src/AppHost
dotnet user-secrets set "Parameters:spa-bff-client-secret"   "dev-secret-for-spa-bff"   --project src/AppHost
dotnet user-secrets set "Parameters:seed-test-user-password" "TestUserPass123!"         --project src/AppHost
```

<!-- samples:end -->

None of these have a built-in default. AppHost fails fast naming the missing key rather than
falling back to a committed credential.

### 2. Run the Solution (.NET Aspire)

The AppHost uses Aspire 17.0.1. If you have an older Aspire CLI on your PATH, run `aspire update --self` before starting the AppHost.

```pwsh
dotnet run --project src/AppHost
```

Aspire will output the URL for the **Aspire Dashboard**, from which you can monitor logs, traces, metrics, and inspect running endpoints.

That is the whole first run. In Development the host applies all pending migrations itself before
serving, so a fresh clone needs no migration-bundle step and no manual port discovery — see
[Database Migrations](#database-migrations) for the deployment path used outside Development.

### 3. Default Ports & Endpoints

| Service | Port / URL | Description |
|---|---|---|
| **IdentityServer Host** | `https://localhost:7201` | OIDC discovery endpoint (`/.well-known/openid-configuration`) & Admin Console (`/Admin`) |
| **Sales.Api** | `https://localhost:7202` | Public Web API (`/api/v1/catalog/items`, `/api/v1/orders`) <!-- samples:line --> |
| **Sales.Web** | `https://localhost:7203` | Public Razor Pages web app (`sales-web` client) <!-- samples:line --> |
| **Sales.Spa.Bff** | `https://localhost:7204` | Public React + TypeScript SPA behind YARP BFF (`sales-spa-bff` client) <!-- samples:line --> |
| **Mailpit** | `http://localhost:8025` | Development mailbox. Catches every email the identity server sends, and delivers none of them |
| **Aspire Dashboard** | `https://localhost:17256` | Telemetry, logs, and distributed application management |

### 4. Development Seed Data

In **Development only**, the host seeds a small amount of example data so the console is usable
immediately. No seeding of any kind occurs in other environments.

<!-- samples:begin -->
Two public client registrations are seeded for the local apps: `sales-web` (`https://localhost:7203`)
and `sales-spa-bff` (`https://localhost:7204`). Edit or delete them from **Admin → Clients**.

<!-- samples:end -->
The host seeds a development administrator. It also seeds a test user when `Seed:TestUserPassword`
is set, and one client for each entry under `Seed:Clients`:

| Account | Email | Password source | Role |
|---|---|---|---|
| System Administrator | `Seed:SysAdminEmail` (`admin@example.com` in `appsettings.Development.json`) | `Seed:SysAdminPassword`, from `Parameters:seed-sysadmin-password` | `SysAdmin` |
| Standard Test User (optional) | `Seed:TestUserEmail` (`testuser@example.com`) | `Seed:TestUserPassword`, from `Parameters:seed-test-user-password` | *(none)* |

---

## Creating the First Administrator

Outside Development, **no administrator is created at startup**. This is deliberate: seeding an
administrator on every boot means an account you delete or demote through the console reappears
the next time the process restarts, silently undoing a revocation.

Instead, provision the first administrator with an explicit one-time command. It connects
directly to `IdentityDb`, so the schema must already exist (migration bundles applied) and the
connection string must be supplied — outside Aspire nothing injects it for you:

```pwsh
dotnet user-secrets set "AdminBootstrap:Email"    "admin@your-company.example"
dotnet user-secrets set "AdminBootstrap:Password" "<a strong password>"

$env:ConnectionStrings__IdentityDb = "Server=...;Database=IdentityDb;User ID=...;Password=...;TrustServerCertificate=True"
dotnet run --project src/IdentityServerProject -- --bootstrap-admin
```

Credentials come from configuration — user secrets, environment variables, or your platform's
secret store. Without a reachable `IdentityDb` the command fails with
`ConnectionString is missing ... 'ConnectionStrings:IdentityDb'` before it does any work.

The command:

- creates the `SysAdmin` role if it does not yet exist;
- creates the user and assigns the role;
- **refuses to modify an account that already exists** — it logs a warning and exits without
  touching passwords or role assignments, so it can never be used to re-elevate a demoted user;
- exits the process when finished rather than continuing into normal web startup.

It falls back to `Seed:SysAdminEmail` / `Seed:SysAdminPassword` when the `AdminBootstrap:*` keys
are not set.

---

## Database Migrations

Each `DbContext` has dedicated migrations under `src/IdentityServerProject/Migrations`:
- `Migrations/Application` (`ApplicationDbContext`)
- `Migrations/Configuration` (`ConfigurationDbContext`)
- `Migrations/Operational` (`PersistedGrantDbContext`)

<!-- samples:begin -->
The sample API keeps its own under `src/Sales.Api/Migrations` (`OrderingDbContext`). It follows the same
rules at startup: it migrates and adds sample catalog items in Development, and only checks elsewhere.
<!-- samples:end -->

### First Run with .NET Aspire

**In Development, nothing here is required.** The host applies pending migrations for all three
contexts itself on startup, so a fresh clone reaches a running application with a single
`dotnet run --project src/AppHost`. Re-running is a no-op once the schema is current.

**Outside Development the host never creates or migrates schemas.** It verifies migration state and
refuses to start when anything is pending, naming the bundle to run. Schema changes stay a
deployment step there, applied through the reviewed bundles below.

The rest of this section is therefore for **Staging, Production, and any environment where you want
to rehearse the deployment path** rather than for ordinary local development.

From the repository root, build the bundles:

```pwsh
dotnet tool restore
./scripts/Create-MigrationBundles.ps1
```

With AppHost still running, use its active SQL Server container and the AppHost SQL password to run
the bundles in order. This snippet discovers Aspire's dynamically assigned host port and does not
print the password:

```pwsh
$sqlContainer = docker ps --filter "name=sqlserver" --format "{{.Names}}" | Select-Object -First 1
if (-not $sqlContainer) { throw "No running AppHost SQL Server container was found." }

$sqlPort = (docker port $sqlContainer 1433/tcp | Select-Object -First 1) -replace '^.*:', ''
$secretLine = dotnet user-secrets list --project src/AppHost/AppHost.csproj |
    Where-Object { $_ -match '^Parameters:sql-password\s*=\s*(.+)$' } |
    Select-Object -First 1
if (-not $secretLine) { throw "The AppHost SQL password is not configured." }
$sqlPassword = [regex]::Match($secretLine, '^Parameters:sql-password\s*=\s*(.+)$').Groups[1].Value

function Invoke-MigrationBundle([string] $bundle, [string] $database) {
    $connection = [System.Data.Common.DbConnectionStringBuilder]::new()
    $connection['Data Source'] = "127.0.0.1,$sqlPort"
    $connection['Initial Catalog'] = $database
    $connection['User ID'] = 'sa'
    $connection['Password'] = $sqlPassword
    $connection['TrustServerCertificate'] = 'True'
    & "./artifacts/migrations/$bundle.exe" --connection $connection.ConnectionString
    if ($LASTEXITCODE -ne 0) { throw "$bundle migration bundle failed." }
}

Invoke-MigrationBundle identity IdentityDb
Invoke-MigrationBundle configuration IdentityConfigDb
Invoke-MigrationBundle operational IdentityOperationalDb
```

<!-- samples:begin -->
For the sample API, also run:

```pwsh
Invoke-MigrationBundle ordering OrderingDb
```

<!-- samples:end -->
After every command reports `Done.`, restart the `identityserver` resource in the Aspire
Dashboard (or restart AppHost). The bundles are idempotent, so it is safe to run them again when
deploying a new migration.

### Generating Migration Bundles for Production

Use the provided PowerShell script to build self-contained EF Core migration executables for CI/CD deployments:

```pwsh
./scripts/Create-MigrationBundles.ps1 -OutputDir "artifacts/migrations"
```

---

## Testing

```pwsh
# Whole solution
dotnet test Sales.slnx

# Unit tests only: fast, and no Docker needed
dotnet test tests/unit/IdentityServerProject.Admin.UnitTests

# Integration tests: the hosted admin console and real SQL Server
dotnet test tests/integration/IdentityServerProject.Admin.IntegrationTests
```

<!-- samples:begin -->
Sample application tests:

```pwsh
dotnet test tests/unit/Sales.Api.UnitTests
dotnet test tests/integration/Sales.Platform.IntegrationTests
```
<!-- samples:end -->

Tests are grouped by what they need to run. `tests/unit` holds tests that run in process with no web host or
database server (in-memory SQLite is allowed). `tests/integration` holds tests that start the app through
`WebApplicationFactory` or use SQL Server. [Playwright tests](tests/e2e/README.md) cover the main
browser journeys.

### Verify a fresh template instance

From the template root, stop any local AppHost using the default ports. With Docker running,
the Aspire CLI installed, a trusted HTTPS development certificate, Node 24.24.0 and PowerShell
7.3 or later, run:

```pwsh
pwsh -NoProfile -File scripts/tests/test-first-run.ps1
```

The check clones the current commit into a temporary directory, renames the projects, builds
the solution and starts Aspire with generated development credentials. It waits for each
application, then runs the Chromium journeys. It stops that AppHost and
removes the temporary SQL volume and clone. Your working tree and user secrets stay separate.
<!-- samples:begin -->

With `-IdentityOnly`, it builds the solution filter, supplies only two credentials and verifies that
the administrator can sign in to a new instance with no sample users or clients.
<!-- samples:end -->

**Docker must be running** for the integration tests. A portion of them provisions real SQL Server containers via
Testcontainers to cover migration adoption, concurrency, and cross-instance behaviour that an
in-memory provider cannot represent. Without a container runtime those tests fail to connect
rather than skipping.

Run the front-end suites separately from the .NET tests, starting each block at the repository root.

<!-- samples:begin -->
**React SPA** (use the Node version in `src/Sales.Spa.Client/.nvmrc`)

```pwsh
cd src/Sales.Spa.Client
npm ci
npm run typecheck
npm test
npm run build
```

<!-- samples:end -->
**Admin console**

```pwsh
cd src/IdentityServerProject
npm ci
npm run test:admin-ui
```

The admin app serves the checked-in tab and responsive table components from `wwwroot/lib`.
Both contain local accessibility fixes. When upgrading either component, review the patches
listed in its header and run `npm run test:admin-ui` before committing the replacement.

---

## Configuration Reference

Key configuration sections in `IdentityServerProject`:

```json
{
  "AllowedHosts": "auth.example.com",
  "AdminConsole": {
    "DefaultPageSize": 10
  },
  "Seed": {
    "SysAdminEmail": "admin@example.com",
    "SysAdminPassword": "<password>",
    "TestUserEmail": "testuser@example.com",
    "TestUserPassword": "<password>",
    "Clients": {
      "my-web-app": {
        "DisplayName": "My web app",
        "Uri": "https://localhost:7203",
        "Secret": "<secret>"
      }
    }
  },
  "AdminBootstrap": {
    "Email": "<administrator email>",
    "Password": "<password>"
  },
  "DataProtection": {
    "CertificatePath": "path/to/cert.pfx",
    "CertificatePassword": "<cert-password>"
  },
  "IdentityServer": {
    "IssuerUri": "https://auth.example.com",
    "SigningCertificatePath": "path/to/signing-cert.pfx",
    "SigningCertificatePassword": "<cert-password>",
    "Caching": {
      "ClientStoreExpirationSeconds": 900,
      "ResourceStoreExpirationSeconds": 900,
      "CorsExpirationSeconds": 900
    }
  }
}
```

The `Seed` section is consumed only by the Development seeder. `AdminBootstrap`
is read only by `--bootstrap-admin`. `AllowedHosts` (one or more explicit hostnames, without `*`),
`IdentityServer:IssuerUri` (an absolute `https://` URI), and the two certificate sections are
required in every environment except Development and Testing.

### Account Settings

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

- `Accounts:ApplicationName` is the name shown on every page, in emails and in authenticator apps.
- `Accounts:AllowRegistration` needs an email server. The host refuses to start without one.
- `Email:Security` is `StartTls`, `Tls` or `None`. `None` is refused when a user name is set, because the password would be sent unencrypted.
- Emails wait in memory and are tried three times. Any still waiting when the host stops are lost, and the user has to ask for another.
- Register `https://<host>/signin-<name>` as the redirect URI at each external provider, for example `https://auth.example.com/signin-contoso`.
- An external sign-in is never linked to an existing account because the email addresses match. The user signs in first and links it from `/Account/Manage`. A new account is created only when registration is on and the provider sends `email_verified` as true.

Under Aspire, registration is on and emails go to Mailpit. Keep passwords and client secrets in user secrets or your
deployment's secret store, not in `appsettings.json`.

---

## Production Checklist

- [ ] `AllowedHosts` set to your explicit public hostname(s) (no `*` wildcard) — the host will not start without it outside Development and Testing.
- [ ] `IdentityServer:IssuerUri` set to your canonical `https://` issuer URL — the host will not start without it outside Development and Testing.
- [ ] `IdentityServer:SigningCertificatePath` and password configured — the host will not start without them.
- [ ] `DataProtection:CertificatePath` and password configured, so the key ring is encrypted at rest.
- [ ] Every migration bundle applied to its database.
- [ ] First administrator created with `--bootstrap-admin`, and the bootstrap credentials removed from configuration afterwards.
- [ ] `Email` configured if users should be able to reset a forgotten password, and `Accounts:ApplicationName` set to your product's name.
- [ ] If registration is on, requests to `/Account/Register` and `/Account/ForgotPassword` limited per client at your proxy or gateway. The host limits emails per address only.
- [ ] Real client registrations created through **Admin → Clients**, and any development placeholders deleted.
- [ ] A Duende IdentityServer license configured if you exceed the free tier — see below.

---

## License

This template's own code is licensed under the [MIT License](LICENSE).

> [!IMPORTANT]
> **Duende IdentityServer is a commercial product**, separately licensed by Duende Software and not
> covered by this repository's MIT license. It is free for development and testing, and for
> qualifying companies and open-source projects, but production use otherwise requires a paid
> license. Review the [Duende licensing terms](https://duendesoftware.com/products/identityserver)
> before deploying, and configure a license key per Duende's instructions once you have one.

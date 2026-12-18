# Duende IdentityServer with Admin Console Template

[![CI](https://github.com/ColmKenna/IdentityServerWithAdminTemplate/actions/workflows/ci.yml/badge.svg)](https://github.com/ColmKenna/IdentityServerWithAdminTemplate/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

A modern, production-ready **Duende IdentityServer** and **ASP.NET Core Identity** starter template for .NET 11, featuring a comprehensive, built-in **Admin Console UI** (`/Admin`), decoupled service architecture, and enterprise security defaults.

The template ships the identity host, its admin console, and an offline-first [mobile app](#mobile-app) starter that signs in against it. Other downstream sample applications are deliberately not included, so what you clone is the part you keep.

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
- [Mobile App](#mobile-app)
- [Testing](#testing)
- [Configuration Reference](#configuration-reference)
- [Production Checklist](#production-checklist)
- [License](#license)

---

## Overview & Architecture

This solution provides a foundation for central authentication and authorization services:

```text
                      +----------------------------------------+
                      |              .NET Aspire               |
                      |                (AppHost)               |
                      +-------------------+--------------------+
                                          |
                                          v
                          +---------------------------------+
                          |       IdentityServerProject     |
                          |   Duende IdentityServer 8       |
                          |   + ASP.NET Core Identity       |
                          |   + /Admin Console UI           |
                          +----------------+----------------+
                                           |
                     +---------------------+---------------------+
                     |                     |                     |
                     v                     v                     v
              [IdentityDb]        [IdentityConfigDb]  [IdentityOperationalDb]
               users, roles          clients, scopes    grants, tokens, keys
               audit, DP keys        API resources      consents, sessions
```

Your own applications sit outside this template. They authenticate against the host over
standard OIDC and OAuth 2.0, and are registered as clients through the Admin Console.

- **IdentityServerProject**: The primary authentication host running Duende IdentityServer with ASP.NET Core Identity. Houses the Razor Pages UI for account workflows (Login, Logout, Access Denied) and the `/Admin` management console.
- **IdentityServerProject.Admin.Services**: A decoupled domain services library containing the business logic, validation, audit generation, and management operations for the admin console. It has no reference to the host's `DbContext` or user type; the host supplies adapters for the persistence ports it defines.
- **AppHost / ServiceDefaults**: .NET Aspire orchestration and shared service defaults (OpenTelemetry, health checks, resilience).
- **IdentityServerProject.Mobile / .Mobile.Core**: An offline-first .NET MAUI Blazor Hybrid app for Android and iOS, registered with the host as a public client. See [Mobile App](#mobile-app).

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
│   ├── IdentityServerProject.Mobile.Core/   # Mobile app: Blazor UI, SQLite store, sign-in, sync (plain net11.0)
│   ├── IdentityServerProject.Mobile/        # MAUI shell for Android and iOS
│   ├── AppHost/                             # .NET Aspire AppHost orchestrator
│   └── ServiceDefaults/                     # Aspire service defaults (OTel, health checks, resilience)
├── tests/
│   ├── unit/
│   │   ├── IdentityServerProject.Admin.UnitTests/       # Page models, services and policies, with no host or database server
│   │   └── IdentityServerProject.Mobile.Core.UnitTests/ # Mobile app tests (xUnit + bUnit)
│   ├── integration/
│   │   └── IdentityServerProject.Admin.IntegrationTests/ # Hosted app (WebApplicationFactory) and SQL Server (Testcontainers)
│   └── e2e/                                 # Browser tests against the running app (none yet)
├── docs/mobile/                         # Mobile app guide
├── scripts/                             # Utility scripts (e.g. migration bundle generation)
├── aspire.config.json                   # Aspire tooling entry point (names the AppHost project)
├── Directory.Packages.props             # Central Package Management (CPM)
├── global.json                          # .NET SDK configuration
├── Sales.slnx                           # Solution definition (everything except the MAUI shell)
└── IdentityServerProject.Mobile.slnx    # Mobile solution (needs the MAUI workloads)
```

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

---

## Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download) (feature band `11.0.100` or later, per `global.json`)
- [Docker Desktop](https://www.docker.com/) or a compatible container runtime — required both for the .NET Aspire SQL Server container and for the SQL Server integration tests
- [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell) (`pwsh`) — required to run `scripts/rename-template.ps1` and `scripts/Create-MigrationBundles.ps1`. Pre-installed on GitHub Actions' `ubuntu-latest` runners; install locally with `dotnet tool install --global PowerShell` if `pwsh` is not already on your `PATH`.
- Node.js (v18+) *optional, only needed for the front-end component tests in `IdentityServerProject`*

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

The script renames every project, namespace, folder, and the solution file from
`IdentityServerProject` to your prefix, and gives the new instance its own identity — a fresh
`UserSecretsId` in every project and its own named SQL Server data volume — so it can run
side by side with another instance generated from the same template without sharing secrets or
data. EF Core migration history is preserved rather than regenerated. See the script's own
`Get-Help ./scripts/rename-template.ps1 -Full` for the complete parameter reference, including
`-HttpsPort` for running two instances concurrently and `-AppId` for the mobile app's
reverse-domain application id (which is also its sign-in redirect scheme).

After renaming: review the diff, then follow [Getting Started](#getting-started) below, substituting
your new prefix everywhere this README says `IdentityServerProject` — including the project paths
and the `.slnx` filename. `AppHost` and `ServiceDefaults` keep their names; they carry no
project-specific identity, so the rename script leaves them alone.

---

## Getting Started

### 1. Configure User Secrets

Before launching via Aspire, configure the required development secrets for `AppHost`:

```pwsh
cd src/AppHost

dotnet user-secrets set "Parameters:sql-password"            "YourStrong@SA!Password"
dotnet user-secrets set "Parameters:razor-client-secret"     "dev-secret-for-razor-client"
dotnet user-secrets set "Parameters:blazor-client-secret"    "dev-secret-for-blazor-client"
dotnet user-secrets set "Parameters:seed-sysadmin-password"  "SysAdminPass123!"
dotnet user-secrets set "Parameters:seed-test-user-password" "TestUserPass123!"
```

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
| **IdentityServer Host** | `https://localhost:5001` | OIDC discovery endpoint (`/.well-known/openid-configuration`) & Admin Console (`/Admin`) |
| **Aspire Dashboard** | Dynamic (see console output) | Telemetry, logs, and distributed application management |

### 4. Development Seed Data

In **Development only**, the host seeds a small amount of example data so the console is usable
immediately. No seeding of any kind occurs in other environments.

Two example client registrations are created, `razorclient` and `blazorclient`, pointing at
`https://localhost:5001` and `https://localhost:5002`. These are placeholders illustrating the
shape of a client record — no application listens on those URLs in this template. Edit or delete
them from **Admin → Clients**. The [mobile app](#mobile-app)'s public client, `mobile-app`, is seeded
alongside them; it needs no secret.

A development administrator and a standard test user are also seeded:

| Account | Email | Password source | Role |
|---|---|---|---|
| System Administrator | `Seed:SysAdminEmail` (`admin@sales.local` in `appsettings.Development.json`) | `Seed:SysAdminPassword`, from `Parameters:seed-sysadmin-password` | `SysAdmin` |
| Standard Test User | `testuser@sales.local` | `Seed:TestUserPassword`, from `Parameters:seed-test-user-password` | *(none)* |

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

After all three commands report `Done.`, restart the `identityserver` resource in the Aspire
Dashboard (or restart AppHost). The bundles are idempotent, so it is safe to run them again when
deploying a new migration.

### Generating Migration Bundles for Production

Use the provided PowerShell script to build self-contained EF Core migration executables for CI/CD deployments:

```pwsh
./scripts/Create-MigrationBundles.ps1 -OutputDir "artifacts/migrations"
```

---

## Mobile App

`IdentityServerProject.Mobile` is an offline-first .NET MAUI Blazor Hybrid app for Android and iOS. It signs in
against this host with authorization code + PKCE through the system browser, keeps its data in SQLite on the
phone, and queues every edit for sync. It ships with one sample record type, `Note`, to replace with your own.

- **No secret, no BFF.** It is a public client (`mobile-app`), with rotating refresh tokens that last 30 days of
  use and at most 90, so a phone can stay offline for days and still sync afterwards.
- **Sync is off by default.** The template has no API for the records; the app speaks a documented push/pull
  contract that your API implements, then you switch sync on.
- **Builds without the workloads.** Everything but the thin MAUI shell is a plain `net11.0` library that is in
  `Sales.slnx` and runs in CI. The shell is in `IdentityServerProject.Mobile.slnx` and needs the Android workload and JDK 21.

Running it on an emulator, registering the client in production, the sync contract, and the checklist for adding
your own entities are in [docs/mobile/README.md](docs/mobile/README.md).

---

## Testing

```pwsh
# Whole solution
dotnet test Sales.slnx

# Unit tests only: fast, and no Docker or MAUI workload needed
dotnet test tests/unit/IdentityServerProject.Admin.UnitTests
dotnet test tests/unit/IdentityServerProject.Mobile.Core.UnitTests

# Integration tests: the hosted admin console and real SQL Server
dotnet test tests/integration/IdentityServerProject.Admin.IntegrationTests
```

Tests are grouped by what they need to run. `tests/unit` holds tests that run in process with no web host or
database server (in-memory SQLite is allowed). `tests/integration` holds tests that start the app through
`WebApplicationFactory` or use SQL Server. `tests/e2e` is reserved for browser tests against the running app.

**Docker must be running** for the integration tests. A portion of them provisions real SQL Server containers via
Testcontainers to cover migration adoption, concurrency, and cross-instance behaviour that an
in-memory provider cannot represent. Without a container runtime those tests fail to connect
rather than skipping.

Front-end component tests for the admin console pages are run separately with Node:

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
  "Clients": {
    "RazorClientUri": "https://localhost:5001",
    "BlazorClientUri": "https://localhost:5002",
    "RazorSecret": "<secret>",
    "BlazorSecret": "<secret>"
  },
  "Seed": {
    "SysAdminEmail": "admin@sales.local",
    "SysAdminPassword": "<password>",
    "TestUserPassword": "<password>"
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

The `Clients` and `Seed` sections are consumed only by the Development seeder. `AdminBootstrap`
is read only by `--bootstrap-admin`. `AllowedHosts` (one or more explicit hostnames, without `*`),
`IdentityServer:IssuerUri` (an absolute `https://` URI), and the two certificate sections are
required in every environment except Development and Testing.

---

## Production Checklist

- [ ] `AllowedHosts` set to your explicit public hostname(s) (no `*` wildcard) — the host will not start without it outside Development and Testing.
- [ ] `IdentityServer:IssuerUri` set to your canonical `https://` issuer URL — the host will not start without it outside Development and Testing.
- [ ] `IdentityServer:SigningCertificatePath` and password configured — the host will not start without them.
- [ ] `DataProtection:CertificatePath` and password configured, so the key ring is encrypted at rest.
- [ ] All three migration bundles applied to their databases.
- [ ] First administrator created with `--bootstrap-admin`, and the bootstrap credentials removed from configuration afterwards.
- [ ] Real client registrations created through **Admin → Clients**, and the `razorclient` / `blazorclient` development placeholders deleted.
- [ ] If you ship the mobile app: its `mobile-app` public client created (see [docs/mobile/README.md](docs/mobile/README.md#registering-the-client)), under an application id from a domain you own rather than `com.example`.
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

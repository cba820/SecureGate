# SecureGate

**A .NET 8 API gateway built on YARP, with JWT authentication, ASP.NET Core Identity roles, database-driven routing and per-request audit logging, plus an MVC admin console for users and roles.**

[![CI](https://github.com/cba820/SecureGate/actions/workflows/ci.yml/badge.svg)](https://github.com/cba820/SecureGate/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/download/dotnet/8.0)

## Contents

- [Overview](#overview)
- [Features](#features)
- [Architecture](#architecture)
- [Tech stack](#tech-stack)
- [Project structure](#project-structure)
- [Getting started](#getting-started)
- [Configuration reference](#configuration-reference)
- [API reference](#api-reference)
- [Dynamic proxy configuration](#dynamic-proxy-configuration)
- [Transaction auditing](#transaction-auditing)
- [Security notes](#security-notes)
- [Running the tests](#running-the-tests)
- [Roadmap](#roadmap)
- [License](#license)

## Overview

SecureGate sits in front of internal HTTP APIs and gives them a single, authenticated entry point:

```
Client → SecureGate (JWT + policy) → YARP → internal API → audit log → response
```

- Clients obtain a JWT from the gateway (`POST /auth/token`) using an ASP.NET Core Identity account.
- Each proxied route declares an authorization policy; YARP enforces it before forwarding the call to a downstream cluster.
- Routes, clusters and destinations live in the database and are reloaded by a background provider when the active configuration version changes. A static `reverseproxy.json` is also supported.
- Every request that reaches an endpoint is recorded in a `GatewayTransactionLogs` table with correlation ids, user, route, destination, status code and duration.
- An admin REST API and an MVC admin console manage users, roles and the proxy configuration.

## Features

**Gateway**
- Reverse proxy with [YARP](https://microsoft.github.io/reverse-proxy/): path matching, transforms (for example `PathPattern` rewrites), clusters with multiple destinations.
- Two configuration sources: the `ReverseProxy` section of `reverseproxy.json` and a custom database-backed `IProxyConfigProvider` with version polling.
- Per-route authorization policies (`ProxyPolicy` = authenticated user).
- `GET /health` liveness endpoint and Swagger UI at `/swagger`.

**Identity and access**
- ASP.NET Core Identity with `Guid` keys stored through EF Core (`AspNetUsers`, `AspNetRoles`, `AspNetUserRoles`, ...).
- JWT bearer tokens (HMAC-SHA256) with role claims; issuer, audience, signature and lifetime validation.
- Account lockout (5 failed attempts, 5 minutes) and a password policy.
- `AdminOnly` policy (role `admin`) protecting every admin endpoint.
- Seeded roles `admin` and `gateway_user` and a configurable bootstrap admin user.

**Administration**
- REST endpoints for users, roles, user-role assignment, proxy configs, routes, clusters and destinations (soft disable instead of delete).
- MVC admin console (`Gateway.AdminUI`):
  - **Users**: create with email and password, delete, view the user id.
  - **Roles**: create, list and delete roles.
  - **Role assignment**: per-user modal showing current roles as badges, adding from a list filtered to roles not yet assigned, removing a role from its badge. The UI enforces at least one role per user (the last role cannot be removed).
  - Dark theme, modal-based workflows to avoid unnecessary navigation, and an in-context reminder to apply least privilege. UI labels are in Spanish.

**Persistence and observability**
- EF Core with a provider switch between SQLite (default) and PostgreSQL.
- Repository + Unit of Work on top of Ardalis.Specification.
- Automatic migrations and seeding on startup in Development.
- Transaction audit middleware with request/correlation ids, allow-listed headers, query-string masking and gateway error codes (`BAD_GATEWAY`, `GATEWAY_TIMEOUT`, `UPSTREAM_ERROR`). Calls to `/auth/token` are audited too (without the body).

## Architecture

### Request flow

```mermaid
flowchart LR
    Client([Client / app]) -->|"1. POST /auth/token<br/>username + password"| Auth["/auth/token<br/>Identity + JwtTokenService"]
    Auth -->|"2. JWT with roles"| Client
    Client -->|"3. request + Bearer JWT"| Pipe

    subgraph SecureGate["Gateway.Api"]
        Pipe["JWT bearer authentication"] --> Policy{"Route policy<br/>(ProxyPolicy / AdminOnly)"}
        Policy -->|"401 / 403"| Reject([Rejected])
        Policy -->|ok| Audit["TransactionLoggingMiddleware"]
        Audit --> Yarp["YARP<br/>route match → transforms → cluster / destination"]
        Provider["DbProxyConfigProvider<br/>polls active version"] -. routes + clusters .-> Yarp
    end

    Yarp -->|"4. forwarded request"| Downstream[(Internal API)]
    Downstream -->|"5. response"| Yarp
    Audit -. "GatewayTransactionLog" .-> DB[(SQLite / PostgreSQL)]
    Provider -. "ProxyConfigs" .-> DB
```

### Project layering

```mermaid
flowchart TB
    UI["Gateway.AdminUI<br/>(MVC console)"] -. HTTP .-> API["Gateway.Api<br/>(host, endpoints, YARP, middleware)"]
    API --> APP["Gateway.Application<br/>(specifications)"]
    API --> INF["Gateway.Infrastructure<br/>(EF Core, Identity, repositories, DB proxy provider)"]
    APP --> DOM["Gateway.Domain<br/>(entities, abstractions)"]
    INF --> DOM
```

More detail (pipeline order, startup sequence, data model, known limitations) is in [docs/architecture.md](docs/architecture.md). The original component diagram is at [docs/images/architecture-diagram.png](docs/images/architecture-diagram.png).

## Tech stack

| Area | Technology |
|---|---|
| Runtime | .NET 8, ASP.NET Core 8 |
| Reverse proxy | YARP (`Yarp.ReverseProxy` 2.3.0) |
| Authentication | JWT bearer (`Microsoft.AspNetCore.Authentication.JwtBearer` 8.0) |
| Identity | ASP.NET Core Identity with EF Core stores |
| Data access | EF Core 8.0 (SQLite provider, Npgsql 8.0 for PostgreSQL) |
| Query patterns | Ardalis.Specification 9.3 (+ EF Core integration), Repository + Unit of Work |
| API docs | Swashbuckle (Swagger UI) 6.6 |
| Admin console | ASP.NET Core MVC, Bootstrap 5.3, Bootstrap Icons |
| Tests | xUnit, FluentAssertions 7, Moq, `Microsoft.AspNetCore.Mvc.Testing`, coverlet |
| CI | GitHub Actions |

## Project structure

```
SecureGate/
├── Gateway.Api/                    # Gateway host
│   ├── Admin/Controllers/          # /_admin/auth, /_admin/users, /_admin/roles, /admin/proxy-config/*
│   ├── Auth/                       # JWT options, AddJwtAuth, JwtTokenService
│   ├── Endpoints/AuthEndpoints.cs  # /auth/token, /auth/me
│   ├── Observability/              # TransactionLoggingMiddleware + options
│   ├── Proxy/ProxyExtensions.cs    # YARP registration, /health
│   ├── appsettings.json
│   └── reverseproxy.json           # static YARP routes/clusters
├── Gateway.AdminUI/                # MVC admin console (calls Gateway.Api over HTTP)
├── Gateway.Application/            # Ardalis specifications
├── Gateway.Domain/                 # Proxy config aggregate, audit entity, IProxyConfigStore
├── Gateway.Infrastructure/
│   ├── Database/                   # DbContext, configurations, options, repositories, migrator
│   ├── Identity/                   # ApplicationUser, IdentitySeed
│   ├── Migrations/                 # EF Core migrations (generated with SQLite)
│   ├── ProxyConfig/                # EfProxyConfigStore, ProxyConfigSeeder
│   └── Yarp/                       # DbProxyConfigProvider, YarpConfigMapper
├── tests/Gateway.Tests/            # unit + integration tests
├── docs/                           # architecture, API and security documentation
├── .github/workflows/ci.yml
├── Gateway.API.sln
└── nuget.config
```

## Getting started

### Prerequisites

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Optional: `dotnet-ef` (`dotnet tool install --global dotnet-ef`) to manage migrations
- Optional: PostgreSQL, only if you switch the provider (see below)

### Run the API

```bash
git clone https://github.com/cba820/SecureGate.git
cd SecureGate
dotnet restore Gateway.API.sln
dotnet run --project Gateway.Api --launch-profile https
```

| Profile | URLs |
|---|---|
| `http` | `http://localhost:5254` |
| `https` | `https://localhost:7189` and `http://localhost:5254` |

Both profiles set `ASPNETCORE_ENVIRONMENT=Development`, so on the first start the API:

1. creates `Gateway.Api/data/gateway.db` (SQLite) and applies the EF Core migrations,
2. seeds the roles `admin` and `gateway_user` and the bootstrap admin user,
3. seeds a sample proxy config (route `/sample-api/{**catch-all}`).

Open `https://localhost:7189/swagger` (or `http://localhost:5254/swagger`) and try:

```bash
curl -s -X POST http://localhost:5254/auth/token \
  -H "Content-Type: application/json" \
  -d '{"username":"admin","password":"Pass_1234"}'
```

### Run the admin console

```bash
dotnet run --project Gateway.AdminUI --launch-profile https
```

The console listens on `https://localhost:7261` (`http://localhost:5293` with the `http` profile) and calls the API at `GatewayApi:BaseUrl` (default `https://localhost:7189/`). If the ASP.NET Core development certificate is not trusted (`dotnet dev-certs https --trust`), the console cannot reach the API over HTTPS; point it to the HTTP endpoint instead:

```bash
# bash
GatewayApi__BaseUrl=http://localhost:5254/ dotnet run --project Gateway.AdminUI --launch-profile https
```

```powershell
# PowerShell
$env:GatewayApi__BaseUrl = "http://localhost:5254/"; dotnet run --project Gateway.AdminUI --launch-profile https
```

### Default development credentials

| Used by | Login | Password |
|---|---|---|
| `POST /auth/token` | user name `admin` | `Pass_1234` |
| Admin console / `POST /_admin/auth/login` | email `admin@local` | `Pass_1234` |

These values come from the `Seed:Admin` section and are **for local development only**. Override them (for example `Seed__Admin__Password`) and replace `Jwt:SigningKey` anywhere else; see [docs/security.md](docs/security.md).

### SQLite or PostgreSQL

The provider is selected with `Database:Provider`:

```json
"Database": {
  "Provider": "Sqlite",
  "Postgres": {
    "ConnectionString": "Host=localhost;Port=5432;Database=gatewaydb;Username=gateway;Password=secret"
  },
  "Sqlite": {
    "ConnectionString": "Data Source=./data/gateway.db"
  }
}
```

- `Sqlite` (default): the database file path is relative to the working directory (`Gateway.Api/` with `dotnet run --project Gateway.Api`); in Development its folder is created on startup.
- `Postgres` (also accepts `PostgreSQL`): uses Npgsql with the configured connection string. The committed migration was generated with the SQLite provider, so a PostgreSQL migration set has to be generated before using PostgreSQL (see [Known limitations](docs/architecture.md#known-limitations)).

### Database and migrations

Migrations are applied automatically **only in Development**. In other environments apply them explicitly:

```bash
dotnet ef database update \
  --project Gateway.Infrastructure/Gateway.Infrastructure.csproj \
  --startup-project Gateway.Api/Gateway.Api.csproj
```

Add a new migration:

```bash
dotnet ef migrations add <Name> \
  --project Gateway.Infrastructure/Gateway.Infrastructure.csproj \
  --startup-project Gateway.Api/Gateway.Api.csproj \
  --output-dir Migrations
```

To start from a clean local database, stop the API and delete `Gateway.Api/data/`.

## Configuration reference

### Gateway.Api

`appsettings.json` (and environment variables using `__` as the separator, e.g. `Jwt__SigningKey`):

| Key | Default | Description |
|---|---|---|
| `Database:Provider` | `Sqlite` | `Sqlite` or `Postgres` (`PostgreSQL` also accepted) |
| `Database:Sqlite:ConnectionString` | `Data Source=./data/gateway.db` | SQLite connection string |
| `Database:Postgres:ConnectionString` | placeholder | PostgreSQL connection string (required when the provider is `Postgres`) |
| `Jwt:Issuer` | `Gateway.Api` | Token issuer, validated on every request |
| `Jwt:Audience` | `InternalApis` | Token audience, validated on every request |
| `Jwt:SigningKey` | `CHANGE_ME_...` | HMAC-SHA256 key; **must be replaced** with a random secret of at least 32 bytes |
| `Jwt:AccessTokenMinutes` | `30` | Lifetime of tokens issued by `/auth/token` |
| `ProxyConfigProvider:PollInterval` | `00:00:10` | How often the DB provider checks the active config version |
| `Seed:Admin:UserName` | `admin` | Bootstrap admin user name (dev default) |
| `Seed:Admin:Email` | `admin@local` | Bootstrap admin email (dev default) |
| `Seed:Admin:Password` | `Pass_1234` | Bootstrap admin password (dev default) |
| `TransactionLogging:Enabled` | `true` | Turns the audit middleware on or off (not in `appsettings.json`; code default) |
| `TransactionLogging:AllowedHeaders` | `x-correlation-id`, `x-request-id`, `user-agent` | Request headers stored in the audit row (code default) |
| `TransactionLogging:MaskQueryKeys` | `password` | Query-string keys whose values are stored as `***` (code default) |
| `Logging:LogLevel:*` | `Information` / `Warning` | Standard ASP.NET Core logging levels |
| `AllowedHosts` | `*` | Standard host filtering |

`reverseproxy.json` holds a standard YARP `ReverseProxy` section (loaded with reload-on-change) for **static** routes that should not be managed through the admin API. It ships empty: the sample route (`/sample-api`) is seeded in the database, where it can be edited live. A static route looks like this:

```json
{
  "ReverseProxy": {
    "Routes": {
      "health_static": {
        "ClusterId": "health_cluster",
        "Match": { "Path": "/static-health/{**catch-all}" },
        "AuthorizationPolicy": "ProxyPolicy",
        "Transforms": [ { "PathPattern": "/{**catch-all}" } ]
      }
    },
    "Clusters": {
      "health_cluster": {
        "Destinations": {
          "d1": { "Address": "http://<downstream-host>:<port>/" }
        }
      }
    }
  }
}
```

Route and cluster IDs must not repeat between this file and the database: YARP validates both sources together. The admin API rejects (409) IDs that already exist in the file.

### Gateway.AdminUI

| Key | Default | Description |
|---|---|---|
| `GatewayApi:BaseUrl` | `https://localhost:7189/` | Base URL of `Gateway.Api` (required) |
| `DetailedErrors` | `true` (Development) | Detailed error pages in Development |
| `Logging:LogLevel:*`, `AllowedHosts` | standard | Standard ASP.NET Core settings |

## API reference

Summary below; request/response bodies, status codes and examples are in **[docs/api.md](docs/api.md)**.

| Method | Path | Auth |
|---|---|---|
| GET | `/health` | Anonymous |
| POST | `/auth/token` | Anonymous |
| GET | `/auth/me` | Authenticated |
| POST | `/_admin/auth/login` | Anonymous (admin role required to get a token) |
| GET, POST | `/_admin/users` | `AdminOnly` |
| GET, PUT, DELETE | `/_admin/users/{id}` | `AdminOnly` |
| GET | `/_admin/users/{id}/roles` | `AdminOnly` |
| POST, DELETE | `/_admin/users/{id}/roles/{roleName}` | `AdminOnly` |
| GET, POST | `/_admin/roles` | `AdminOnly` |
| DELETE | `/_admin/roles/{roleName}` | `AdminOnly` |
| GET | `/admin/proxy-config/active` | `AdminOnly` |
| GET | `/admin/proxy-config/{id}` | `AdminOnly` |
| POST | `/admin/proxy-config` | `AdminOnly` |
| POST | `/admin/proxy-config/{id}/deactivate` | `AdminOnly` |
| POST | `/admin/proxy-config/{id}/set-active` | `AdminOnly` |
| GET, POST | `/admin/proxy-config/routes` | `AdminOnly` |
| DELETE | `/admin/proxy-config/routes/{routeId}` | `AdminOnly` |
| GET, POST | `/admin/proxy-config/clusters` | `AdminOnly` |
| DELETE | `/admin/proxy-config/clusters/{clusterId}` | `AdminOnly` |
| GET, POST | `/admin/proxy-config/clusters/{clusterId}/destinations` | `AdminOnly` |
| DELETE | `/admin/proxy-config/clusters/{clusterId}/destinations/{destinationId}` | `AdminOnly` |
| any | proxied routes (e.g. `/sample-api/{**catch-all}`) | Route policy |

Example: create a user and give it the `gateway_user` role.

```bash
ADMIN=$(curl -s -X POST http://localhost:5254/auth/token -H "Content-Type: application/json" \
  -d '{"username":"admin","password":"Pass_1234"}' | jq -r .accessToken)

USER_ID=$(curl -s -X POST http://localhost:5254/_admin/users \
  -H "Authorization: Bearer $ADMIN" -H "Content-Type: application/json" \
  -d '{"email":"jane@example.com","password":"Secret123"}' | jq -r .id)

curl -i -X POST "http://localhost:5254/_admin/users/$USER_ID/roles/gateway_user" \
  -H "Authorization: Bearer $ADMIN"
```

## Dynamic proxy configuration

`DbProxyConfigProvider` (in `Gateway.Infrastructure/Yarp`) implements YARP's `IProxyConfigProvider` and runs as a hosted service:

1. Before the host starts serving requests (in the hosted service's `StartAsync`) it loads the **active** proxy config (highest `Version` with `IsActive = true`, including routes, transforms, clusters and destinations) through `IProxyConfigStore`.
2. `YarpConfigMapper` converts it to YARP `RouteConfig`/`ClusterConfig` objects, skipping disabled routes, clusters and destinations. Transforms are stored as generic key/value pairs, so any YARP transform can be persisted.
3. The new snapshot replaces the previous one and the previous snapshot's change token is signalled, so YARP applies it without a restart.
4. Every `ProxyConfigProvider:PollInterval` (default 10 seconds) it reads only the active version number and reloads when it differs from the loaded one.

Every admin change (adding or disabling a route, cluster or destination) increments the active config's `Version` in the same transaction, so it is applied **within one poll interval, without a restart**. `set-active` activates the target config with a version higher than any existing one, so switching configs is detected the same way.

The static `reverseproxy.json` provider is registered as well, and YARP validates both sources as a whole. To keep the database snapshot valid, the admin API returns `409 Conflict` for a route or cluster ID that already exists in `reverseproxy.json`, for a duplicate active route ID, and when disabling a cluster that active routes still use.

## Transaction auditing

`TransactionLoggingMiddleware` stores one `GatewayTransactionLog` row per request that reaches an endpoint:

| Captured | Fields |
|---|---|
| Correlation | `TimestampUtc`, `TraceId`, `RequestId` (from `x-request-id` or generated and echoed back), `CorrelationId` (`x-correlation-id`, else `x-request-id`, else `RequestId`) |
| User | `UserId`, `Username` (when authenticated) |
| Request | `HttpMethod`, `InboundPath`, `InboundQuery` (masked), `InboundIp`, `UserAgent`, allow-listed `InboundHeaders`, `RequestBodySizeBytes` |
| Routing | `RouteId`, `ClusterId`, `DestinationAddress`, `ProxiedPath` |
| Result | `StatusCode`, `DurationMs`, `ErrorCode`, `ErrorMessage` |

Bodies are never stored, and a failure while saving the audit row never breaks the response. Requests rejected by the authorization middleware (401/403) are not recorded because the middleware runs after authorization.

## Security notes

- **Change `Jwt:SigningKey`.** The value in `appsettings.json` is a placeholder; anyone who knows it can mint valid tokens.
- **Default credentials are development-only.** Override `Seed:Admin:*` or change the admin password after the first start.
- The API does not force HTTPS and Swagger is enabled in every environment; put TLS in front of the gateway and restrict Swagger outside Development.
- Routes without an `AuthorizationPolicy` are proxied anonymously.
- Tokens are not revocable before expiry (no refresh tokens yet).

The full hardening checklist is in **[docs/security.md](docs/security.md)**.

## Running the tests

```bash
dotnet test Gateway.API.sln
```

With results and coverage, as CI runs them:

```bash
dotnet test Gateway.API.sln -c Release \
  --logger "trx;LogFileName=test-results.trx" \
  --results-directory TestResults \
  --collect:"XPlat Code Coverage"
```

`tests/Gateway.Tests` contains:

| Area | What is covered |
|---|---|
| `Auth/JwtTokenServiceTests` | Claims (`sub`, `jti`, `iat`, roles), issuer/audience, expiry, signature validation with the right and a wrong key |
| `Specifications/ProxyConfigSpecificationTests` | `ActiveProxyConfigSpec` and `ProxyConfigByIdSpec` evaluated against in-memory lists |
| `Yarp/YarpConfigMapperTests` | Mapping of domain routes, transforms, clusters and destinations to YARP config, including disabled items |
| `Yarp/DbProxyConfigProviderTests` | Initial load completed inside `StartAsync`, recovery when the database is not available at startup, change-token signalling, reload on version change, no reload when the version is unchanged |
| `Domain/ProxyConfigRootTests` | Version publishing, activation with an explicit version and its guard, deactivation |
| `Observability/TransactionLoggingMiddlewareTests` | Persisted fields, request/correlation ids, query masking, error codes, exception handling, fail-safe persistence |
| `Integration/GatewayApiTests` | `WebApplicationFactory<Program>` on a temporary SQLite file: health, token issuance (valid and invalid credentials), `/auth/me`, 401 on protected admin and proxy endpoints, admin login and role listing |
| `Integration/ProxyRoutesAdminTests` | Database routes served next to a static file route; cluster → destination → route added through the admin API and served without a restart, then disabled; version bump on every change; 409 for IDs that collide with `reverseproxy.json`, duplicate route IDs and clusters still in use |
| `Integration/ProxyConfigSwitchTests` | `set-active` activates an inactive config with a higher version, YARP follows the switch and switching back restores the routes |

CI ([.github/workflows/ci.yml](.github/workflows/ci.yml)) builds in Release and runs the tests on every push and pull request to `main`, publishing the TRX results and Cobertura coverage as a build artifact.

## Roadmap

Planned work, not implemented yet:

- [x] Admin edits applied live (each change bumps the active config version)
- [x] Route and cluster IDs validated against `reverseproxy.json` so both sources can coexist
- [ ] Proxy routes/clusters pages in the admin console
- [ ] PostgreSQL-specific migrations
- [ ] Refresh tokens and token revocation
- [ ] External OAuth / OpenID Connect identity providers
- [ ] Fine-grained, permission-based policies per role
- [ ] Rate limiting
- [ ] Circuit breaker and retries for downstream calls
- [ ] Metrics and tracing export
- [ ] Richer health checks (database, downstream clusters)
- [ ] Container images and a compose setup

## License

Released under the [MIT License](LICENSE).

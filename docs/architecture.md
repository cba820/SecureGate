# Architecture

This document describes how SecureGate is put together: the projects and their dependencies, the HTTP pipeline, the startup sequence, how the reverse-proxy configuration is loaded from the database, and what is audited.

- [Solution layout](#solution-layout)
- [Request pipeline](#request-pipeline)
- [Startup sequence](#startup-sequence)
- [Dynamic proxy configuration](#dynamic-proxy-configuration)
- [Data model](#data-model)
- [Transaction auditing](#transaction-auditing)
- [Admin console](#admin-console)
- [Known limitations](#known-limitations)
- [Detailed diagram](#detailed-diagram)

## Solution layout

```mermaid
flowchart TB
    subgraph Presentation
        API["Gateway.Api<br/>ASP.NET Core host: YARP, JWT bearer,<br/>minimal endpoints, admin controllers, middleware"]
        UI["Gateway.AdminUI<br/>ASP.NET Core MVC admin console"]
    end
    APP["Gateway.Application<br/>Ardalis.Specification query specs"]
    INF["Gateway.Infrastructure<br/>EF Core DbContext, Identity stores, migrations,<br/>repositories / unit of work, DB-backed YARP provider"]
    DOM["Gateway.Domain<br/>Proxy config aggregate, audit entity,<br/>IProxyConfigStore abstraction"]
    TESTS["tests/Gateway.Tests<br/>xUnit unit + integration tests"]

    API --> APP
    API --> INF
    API --> DOM
    APP --> DOM
    INF --> DOM
    UI -. "HTTP (JSON + Bearer token)" .-> API
    TESTS --> API
```

| Project | Responsibility |
|---|---|
| `Gateway.Domain` | Entities with no framework dependencies: `ProxyConfigRoot`, `ProxyRoute`, `RouteTransform`, `ProxyCluster`, `ProxyDestination`, `GatewayTransactionLog`, and the `IProxyConfigStore` abstraction. |
| `Gateway.Application` | Query specifications built with Ardalis.Specification: `ActiveProxyConfigSpec` (active configs ordered by `Version` desc, with routes/transforms/clusters/destinations) and `ProxyConfigByIdSpec`. |
| `Gateway.Infrastructure` | `GatewayDbContext` (extends `IdentityDbContext` with `Guid` keys), entity configurations, EF Core migrations, SQLite/PostgreSQL provider switch, `EfRepository<T>` + `UnitOfWork`, `EfProxyConfigStore`, `DbProxyConfigProvider` + `YarpConfigMapper`, Identity and proxy-config seeders. |
| `Gateway.Api` | The gateway host: JWT bearer authentication, authorization policies, YARP, `/auth/*` minimal endpoints, `/_admin/*` and `/admin/proxy-config/*` controllers, `TransactionLoggingMiddleware`, Swagger. |
| `Gateway.AdminUI` | MVC admin console. It has no database access of its own; it calls `Gateway.Api` over HTTP and keeps the admin JWT in the server-side session. |

The layering is pragmatic rather than strict: admin controllers in `Gateway.Api` use `IUnitOfWork` from `Gateway.Infrastructure` directly together with the specifications from `Gateway.Application`.

## Request pipeline

Middleware order as registered in `Gateway.Api/Program.cs`:

```mermaid
flowchart LR
    C([Client]) --> K[Kestrel]
    K --> SW{"/swagger?"}
    SW -- yes --> SWUI[Swagger UI / JSON]
    SW -- no --> AUTHN["UseAuthentication<br/>JWT bearer"]
    AUTHN --> AUTHZ{"UseAuthorization<br/>endpoint policy"}
    AUTHZ -- "fails" --> E401([401 / 403])
    AUTHZ -- "passes" --> LOG["TransactionLoggingMiddleware"]
    LOG --> EP{Matched endpoint}
    EP --> MIN["Minimal endpoints<br/>/auth/token, /auth/me, /health"]
    EP --> CTRL["Controllers<br/>/_admin/*, /admin/proxy-config/*"]
    EP --> YARP["YARP route<br/>transforms + forwarder"]
    YARP --> DS[(Downstream API)]
    LOG -. "persist GatewayTransactionLog" .-> DB[(SQLite / PostgreSQL)]
```

Key points:

- **Authentication**: a single JWT bearer scheme validates issuer, audience, signing key (HMAC-SHA256) and lifetime with a 30-second clock skew.
- **Authorization policies** (`Gateway.Api/Auth/AuthExtensions.cs`):
  - `ProxyPolicy` requires an authenticated user. Proxy routes opt into it through their `AuthorizationPolicy` field.
  - `AdminOnly` requires the `admin` role. All `/_admin/users`, `/_admin/roles` and `/admin/proxy-config/*` controllers use it.
- **YARP** authorizes each proxied route with the policy configured on the route, then applies the route transforms (for example `PathPattern`) and forwards the request to a destination of the route's cluster.
- **Auditing** runs after authorization, so it records every request that reaches an endpoint (including `/auth/token`). Requests rejected by the authorization middleware (401/403) and Swagger requests are not recorded.

## Startup sequence

`Gateway.Api/Program.cs` runs these steps before it starts listening:

1. **Migrations**: `DatabaseMigrator.MigrateAsync` applies EF Core migrations **only in the `Development` environment**. When the provider is SQLite it first creates the folder of the database file (for example `./data/`). Failures are logged and startup continues.
2. **Identity seed** (`IdentitySeed`): creates the roles `gateway_user` and `admin` if they do not exist, and a bootstrap admin user from the `Seed:Admin` configuration section (defaults: `admin` / `admin@local` / `Pass_1234`) with both roles.
3. **Proxy config seed** (`ProxyConfigSeeder`): if the `ProxyConfigs` table is empty, inserts an active config with `Version = 1` holding one sample route (`sample_api_all`, path `/sample-api/{**catch-all}`, policy `ProxyPolicy`, transform `PathPattern: /{**catch-all}`) and one cluster (`sample_api_cluster`) with one destination.

Outside `Development` the schema must already exist (see [Getting started](../README.md#database-and-migrations)); otherwise the Identity seed fails and the host does not start.

## Dynamic proxy configuration

YARP receives its routes and clusters from two `IProxyConfigProvider` implementations, both registered at startup:

| Provider | Source | Registered in |
|---|---|---|
| YARP configuration provider | `ReverseProxy` section of `Gateway.Api/reverseproxy.json` (loaded with `reloadOnChange: true`) | `Gateway.Api/Proxy/ProxyExtensions.cs` (`LoadFromConfig`) |
| `DbProxyConfigProvider` | Active `ProxyConfigRoot` in the database | `Gateway.Infrastructure/DependencyInjection.cs` (`AddReverseProxyConfiguration`) |

`DbProxyConfigProvider` is both an `IProxyConfigProvider` and a hosted `BackgroundService`:

```mermaid
sequenceDiagram
    participant H as DbProxyConfigProvider
    participant S as IProxyConfigStore (EF Core)
    participant Y as YARP
    H->>S: GetActiveAsync() in StartAsync, before requests are served
    S-->>H: highest-version active ProxyConfigRoot
    H->>H: YarpConfigMapper.Map(root)
    H->>Y: swap snapshot + signal change token
    loop every ProxyConfigProvider:PollInterval (default 10 s)
        H->>S: GetActiveVersionAsync()
        S-->>H: version
        alt version differs from loaded snapshot
            H->>S: GetActiveAsync()
            H->>Y: swap snapshot + signal change token
        else same version
            H->>H: no-op
        end
    end
```

- The **active config** is the row with `IsActive = true` and the highest `Version`.
- `YarpConfigMapper` keeps only active routes, active clusters and active destinations. Each `RouteTransform` (`Key`/`Value`) becomes one YARP transform dictionary, so any YARP transform can be stored without changing the schema. Destination IDs are matched case-insensitively.
- Change detection compares **only the version number**, which keeps polling cheap (one scalar query per interval). Every write through the admin API therefore bumps the version: route, cluster and destination changes call `ProxyConfigRoot.PublishNewVersion()`, and `set-active` calls `ActivateAsVersion(max + 1)` so a switch to another config is never mistaken for "no change".
- The initial load runs in `StartAsync`, which the host awaits before Kestrel accepts requests, so database routes exist from the first request. If the database is unreachable at that moment the error is logged and the polling loop retries.
- YARP validates the routes and clusters of **both providers together**; a duplicated ID would make it reject the whole database snapshot. `reverseproxy.json` therefore ships empty, and the admin API rejects IDs present in the file, duplicate active route IDs, and disabling a cluster that active routes still reference.
- Proxy entities get their `Guid` key in the domain constructor, so their EF Core configuration marks the key as `ValueGeneratedNever()`. Otherwise EF Core would treat a new child entity added to a tracked collection as an existing row and issue an `UPDATE` that affects no rows.

## Data model

```mermaid
erDiagram
    ProxyConfigs ||--o{ ProxyRoutes : contains
    ProxyConfigs ||--o{ ProxyClusters : contains
    ProxyRoutes ||--o{ RouteTransforms : has
    ProxyClusters ||--o{ ProxyDestinations : has
    ProxyConfigs {
        guid Id
        long Version
        bool IsActive
        datetimeoffset CreatedAt
    }
    ProxyRoutes {
        guid Id
        string RouteId
        string ClusterId
        string PathMatch
        string AuthorizationPolicy
        bool IsActive
    }
    RouteTransforms {
        guid Id
        string Key
        string Value
    }
    ProxyClusters {
        guid Id
        string ClusterId
        bool IsActive
    }
    ProxyDestinations {
        guid Id
        string DestinationId
        string Address
        bool IsActive
    }
```

The same `GatewayDbContext` also holds the ASP.NET Core Identity tables (`AspNetUsers`, `AspNetRoles`, `AspNetUserRoles`, `AspNetUserClaims`, `AspNetRoleClaims`, `AspNetUserLogins`, `AspNetUserTokens`) and the `GatewayTransactionLogs` audit table.

Deleting through the admin API is a **soft disable** (`IsActive = false`) for routes, clusters and destinations; rows are kept.

## Transaction auditing

`TransactionLoggingMiddleware` (`Gateway.Api/Observability`) writes one `GatewayTransactionLog` row per request that reaches it, through `IUnitOfWork`:

| Group | Fields |
|---|---|
| Correlation | `TimestampUtc`, `TraceId` (current `Activity` trace id or `HttpContext.TraceIdentifier`), `RequestId`, `CorrelationId` |
| User | `UserId` (from the `NameIdentifier` claim when it is a GUID), `Username` |
| Request | `HttpMethod`, `InboundPath`, `InboundQuery` (masked), `InboundIp`, `UserAgent`, `InboundHeaders` (allow-listed, JSON), `RequestBodySizeBytes` (from `Content-Length`) |
| Routing | `RouteId`, `ClusterId`, `DestinationAddress` (destination base address + inbound path and query, before transforms), `ProxiedPath` |
| Outcome | `StatusCode`, `DurationMs`, `ErrorCode`, `ErrorMessage` |

Behavior:

- **Request id**: taken from the `x-request-id` header; if missing, a new GUID is generated and returned in the `x-request-id` response header.
- **Correlation id**: `x-correlation-id`, else `x-request-id`, else the request id.
- **Query masking**: values of the keys in `TransactionLogging:MaskQueryKeys` (default `password`) are replaced with `***`.
- **Error codes**: an exception thrown downstream of the middleware is recorded as status 500 with the exception type as `ErrorCode` and is re-thrown; status 502 becomes `BAD_GATEWAY`, 504 becomes `GATEWAY_TIMEOUT`, any other 5xx becomes `UPSTREAM_ERROR`.
- **Fail-safe**: if saving the log fails, the error is swallowed and the response is not affected.
- Request and response bodies are never stored. `ClientId` and `ResponseBodySizeBytes` exist in the schema but are not populated yet.

## Admin console

`Gateway.AdminUI` is an ASP.NET Core MVC app (Bootstrap, dark theme; UI labels are in Spanish):

- **Login** posts to `POST /_admin/auth/login` on the API. Only users with the `admin` role get a token. The JWT is stored in the server-side session (HttpOnly cookie, 8-hour idle timeout) and attached as a Bearer token to every API call.
- **Users**: list (with user id), create (email + password), delete, and a per-user modal to manage roles: current roles as badges, add from a list filtered to unassigned roles, remove by clicking a badge. The UI keeps at least one role per user (the last role cannot be removed from the modal).
- **Roles**: list, create and delete.
- Proxy routes and clusters are managed through the API only (no UI pages yet).

## Known limitations

These are current behaviors of the code, documented so they are not mistaken for features:

- **Hand edits to `reverseproxy.json` are not validated against the database.** The admin API prevents ID collisions, but if the file is edited to reuse a route or cluster ID that exists in the database, YARP rejects the next database snapshot and keeps the previous one (the rejection is logged by YARP).
- **Deactivating the only active config keeps the last snapshot.** When no config is active, `DbProxyConfigProvider` logs a warning and leaves the previously loaded routes in place instead of clearing them. Activate an empty config with `set-active` to remove all database routes.
- **Migrations are SQLite-specific.** The committed migration (`Gateway.Infrastructure/Migrations/20260224182109_InitialMigrations`) was generated with the SQLite provider (`TEXT`/`INTEGER` column types). The PostgreSQL provider is wired in, but running against PostgreSQL needs a PostgreSQL-generated migration set.
- **`/auth/me` returns `subject: null`** for tokens issued by `/auth/token`: the JWT handler maps the `sub` claim to `ClaimTypes.NameIdentifier` and the token has no name claim, so neither lookup in the endpoint matches. Roles are returned correctly.

## Detailed diagram

The original component diagram (middleware pipeline, endpoints, YARP engine, JWT and Identity services, infrastructure and database):

![SecureGate architecture diagram](images/architecture-diagram.png)

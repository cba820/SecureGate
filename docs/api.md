# API reference

All endpoints are served by `Gateway.Api`. With the default launch profiles the base URL is `http://localhost:5254` (profile `http`) or `https://localhost:7189` (profile `https`). Interactive documentation is available at `/swagger`.

JSON uses camelCase property names; request property names are matched case-insensitively.

**Auth column legend**

| Value | Meaning |
|---|---|
| Anonymous | No token required |
| Authenticated | Any valid Bearer token |
| `AdminOnly` | Valid Bearer token whose role claims include `admin` |
| Route policy | The policy stored on the proxy route (`ProxyPolicy` = any authenticated user) |

Requests without a valid token to a protected endpoint return **401**; a valid token without the required role returns **403**.

- [Health](#health)
- [Authentication](#authentication)
- [Users (`/_admin/users`)](#users)
- [Roles (`/_admin/roles`)](#roles)
- [Proxy config (`/admin/proxy-config`)](#proxy-config)
- [Proxy routes (`/admin/proxy-config/routes`)](#proxy-routes)
- [Proxy clusters and destinations (`/admin/proxy-config/clusters`)](#proxy-clusters-and-destinations)
- [Proxied traffic](#proxied-traffic)

## Health

| Method | Path | Auth | Response |
|---|---|---|---|
| GET | `/health` | Anonymous | `200 {"status":"ok"}` |

## Authentication

| Method | Path | Auth | Description |
|---|---|---|---|
| POST | `/auth/token` | Anonymous | Issue an access token for a user name + password |
| GET | `/auth/me` | Authenticated | Echo the subject and roles of the current token |
| POST | `/_admin/auth/login` | Anonymous | Issue an admin token for an email + password (used by the admin console) |

### `POST /auth/token`

Looks the user up **by user name**, checks the password with lockout enabled (5 failed attempts lock the account for 5 minutes) and issues a JWT with the user's roles.

```http
POST /auth/token
Content-Type: application/json

{ "username": "admin", "password": "Pass_1234" }
```

```json
{
  "accessToken": "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...",
  "tokenType": "Bearer",
  "expiresInSeconds": 1800
}
```

- `401` for an unknown user, a wrong password or a locked-out account.
- Claims: `sub` (user name), `iss`, `aud`, `iat`, `jti`, `nbf`, `exp` and one role claim per role. Lifetime: `Jwt:AccessTokenMinutes`.

### `GET /auth/me`

```json
{ "subject": null, "roles": ["admin", "gateway_user"] }
```

`subject` is currently `null` for tokens issued by `/auth/token` (see [Known limitations](architecture.md#known-limitations)).

### `POST /_admin/auth/login`

Looks the user up **by email**. Returns `401` for unknown email or wrong password and `403` when the user does not have the `admin` role.

```http
POST /_admin/auth/login
Content-Type: application/json

{ "email": "admin@local", "password": "Pass_1234" }
```

```json
{ "accessToken": "eyJhbGciOi...", "expiresAt": "2026-01-01T20:00:00+00:00" }
```

The token is valid for 8 hours and carries `sub` (user id), `email`, `nameidentifier` (user id), `name` (email) and the role claims. It is signed with the same issuer, audience and key as `/auth/token`, so both kinds of token are accepted by every endpoint.

## Users

Base path `/_admin/users`. All endpoints require `AdminOnly`.

| Method | Path | Body | Success | Errors |
|---|---|---|---|---|
| GET | `/_admin/users` | | `200` array of `UserResponse`, ordered by email | |
| GET | `/_admin/users/{id}` | | `200 UserResponse` | `404` |
| POST | `/_admin/users` | `{ "email", "password" }` | `200 UserResponse` | `400` missing fields or Identity validation errors, `409` email exists |
| PUT | `/_admin/users/{id}` | `{ "email"?, "lockoutEnabled"? }` | `204` | `400`, `404` |
| DELETE | `/_admin/users/{id}` | | `204` | `400`, `404` |
| GET | `/_admin/users/{id}/roles` | | `200` array of role names | `404` |
| POST | `/_admin/users/{id}/roles/{roleName}` | | `204` | `404` user or role not found, `400` |
| DELETE | `/_admin/users/{id}/roles/{roleName}` | | `204` | `404`, `400` |

```json
// POST /_admin/users
{ "email": "jane@example.com", "password": "Secret123" }

// UserResponse
{
  "id": "6f1c2a8e-0c1d-4b4f-9a43-2f8d0f6c9b10",
  "email": "jane@example.com",
  "emailConfirmed": true,
  "lockoutEnabled": true,
  "lockoutEnd": null
}
```

Notes:

- The email is also used as the user name, so `POST /auth/token` for this user takes the email as `username`.
- New users are created with `emailConfirmed: true` and no roles.
- Password rules: at least 8 characters, one digit and one lowercase letter (uppercase and non-alphanumeric characters are not required).

## Roles

Base path `/_admin/roles`. All endpoints require `AdminOnly`.

| Method | Path | Body | Success | Errors |
|---|---|---|---|---|
| GET | `/_admin/roles` | | `200` array of `{ "id", "name" }`, ordered by name | |
| POST | `/_admin/roles` | `{ "name": "billing_reader" }` | `200 { "id", "name" }` | `400` empty name, `409` exists |
| DELETE | `/_admin/roles/{roleName}` | | `204` | `404`, `400` |

The seeded roles are `admin` and `gateway_user`.

## Proxy config

Base path `/admin/proxy-config`. All endpoints require `AdminOnly`. The **active config** is the one with `isActive = true` and the highest `version`.

| Method | Path | Body | Success | Errors |
|---|---|---|---|---|
| GET | `/admin/proxy-config/active` | | `200` full config (routes with transforms, clusters with destinations) | `404` no active config |
| GET | `/admin/proxy-config/{id}` | | `200` full config | `404` |
| POST | `/admin/proxy-config` | `{ "version": 1, "isActive": true }` (both optional) | `201 { "id", "version", "isActive" }` + `Location` header | |
| POST | `/admin/proxy-config/{id}/deactivate` | | `200 { "message", "id", "isActive": false }` | `404` |
| POST | `/admin/proxy-config/{id}/set-active` | | `200 { "message", "activeId", "version" }` | `404` |

`set-active` deactivates every other active config and activates the target with a `version` higher than any existing config, so the gateway detects the switch on its next poll. Calling it on the config that is already active is a no-op.

Example `GET /admin/proxy-config/active` (seeded config, ids shortened):

```json
{
  "id": "dbbecde9-...",
  "version": 1,
  "isActive": true,
  "createdAt": "2026-01-01T12:00:00+00:00",
  "routes": [
    {
      "id": "0e386ce8-...",
      "routeId": "sample_api_all",
      "clusterId": "sample_api_cluster",
      "pathMatch": "/sample-api/{**catch-all}",
      "authorizationPolicy": "ProxyPolicy",
      "isActive": true,
      "transforms": [ { "id": "d6c86e73-...", "key": "PathPattern", "value": "/{**catch-all}" } ]
    }
  ],
  "clusters": [
    {
      "id": "170006af-...",
      "proxyConfigId": "dbbecde9-...",
      "clusterId": "sample_api_cluster",
      "isActive": true,
      "destinations": [ { "id": "d06fb508-...", "destinationId": "d1", "address": "http://<downstream-host>:<port>/", "isActive": true } ]
    }
  ]
}
```

## Proxy routes

Base path `/admin/proxy-config/routes`. All endpoints require `AdminOnly` and operate on the active config.

| Method | Path | Body | Success | Errors |
|---|---|---|---|---|
| GET | `/admin/proxy-config/routes` | | `200` active routes of the active config | `404` no active config |
| POST | `/admin/proxy-config/routes` | `AddRouteRequest` | `200 { "message", "routeId", "clusterId", "version" }` | `400` cluster missing or inactive, `409` route ID already active or defined in `reverseproxy.json`, `404` |
| DELETE | `/admin/proxy-config/routes/{routeId}` | | `200 { "message", "routeId", "version" }` (soft disable) | `404` |

```json
// AddRouteRequest
{
  "routeId": "orders_all",
  "clusterId": "orders_cluster",
  "pathMatch": "/orders/{**catch-all}",
  "authorizationPolicy": "ProxyPolicy",
  "transforms": [
    { "key": "PathPattern", "value": "/{**catch-all}" }
  ]
}
```

`authorizationPolicy` and `transforms` are optional. A route without a policy is proxied without authentication. Each transform is a YARP transform expressed as one key/value pair.

## Proxy clusters and destinations

Base path `/admin/proxy-config/clusters`. All endpoints require `AdminOnly` and operate on the active config.

| Method | Path | Body | Success | Errors |
|---|---|---|---|---|
| GET | `/admin/proxy-config/clusters` | | `200` active clusters with their destinations | `404` |
| POST | `/admin/proxy-config/clusters` | `{ "clusterId": "orders_cluster" }` | `200 { "message", "clusterId", "version" }` | `409` exists or defined in `reverseproxy.json`, `404` |
| DELETE | `/admin/proxy-config/clusters/{clusterId}` | | `200 { "message", "clusterId", "version" }` (soft disable) | `409` still used by active routes, `404` |
| GET | `/admin/proxy-config/clusters/{clusterId}/destinations` | | `200` active destinations | `404` cluster missing or inactive |
| POST | `/admin/proxy-config/clusters/{clusterId}/destinations` | `{ "destinationId": "d1", "address": "http://orders:8080/" }` | `200 { "message", "clusterId", "destinationId", "address", "version" }` | `409` exists, `404` |
| DELETE | `/admin/proxy-config/clusters/{clusterId}/destinations/{destinationId}` | | `200 { "message", "clusterId", "destinationId", "version" }` (soft disable) | `404` |

Typical order to add a new downstream: create the cluster, add one or more destinations, then add the route that points to the cluster. Every change increments the active config `version` (returned in the response), and the gateway applies it within `ProxyConfigProvider:PollInterval` (10 seconds by default) without a restart (see [Dynamic proxy configuration](architecture.md#dynamic-proxy-configuration)).

## Proxied traffic

Any request matching a YARP route is forwarded to a destination of the route's cluster after the route's authorization policy passes. With the sample route:

```bash
TOKEN=$(curl -s -X POST http://localhost:5254/auth/token \
  -H "Content-Type: application/json" \
  -d '{"username":"admin","password":"Pass_1234"}' | jq -r .accessToken)

# /sample-api/ping is rewritten to /ping by the PathPattern transform
curl -i http://localhost:5254/sample-api/ping -H "Authorization: Bearer $TOKEN"
```

- Without a token: `401`.
- Downstream unreachable or timing out: the gateway answers with YARP's error status (for example `504`), and the audit row gets `ErrorCode = GATEWAY_TIMEOUT`.
- Sending `x-correlation-id` / `x-request-id` headers lets you find the request in `GatewayTransactionLogs`.

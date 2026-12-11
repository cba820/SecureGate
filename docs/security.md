# Security

This document explains how authentication and authorization work in SecureGate and what must be changed before running it anywhere other than a developer machine.

> The defaults in this repository (signing key, admin password, HTTP-only launch profile) are **for local development only**.

## Authentication (JWT)

`Gateway.Api` issues and validates its own JSON Web Tokens.

| Aspect | Implementation |
|---|---|
| Algorithm | HMAC-SHA256 with the symmetric key in `Jwt:SigningKey` |
| Validation | Issuer (`Jwt:Issuer`), audience (`Jwt:Audience`), signing key and lifetime are all validated; clock skew is 30 seconds |
| User tokens | `POST /auth/token`: credentials checked with ASP.NET Core Identity (`SignInManager.CheckPasswordSignInAsync`, lockout enabled); lifetime `Jwt:AccessTokenMinutes` (default 30) |
| Admin console tokens | `POST /_admin/auth/login`: only users in the `admin` role; fixed 8-hour lifetime |
| Claims | `sub`, `jti` (unique per token), `iat`, role claims; admin tokens also carry user id and email |
| Storage of passwords | ASP.NET Core Identity password hashing in the `AspNetUsers` table |

Both token types share the same issuer, audience and key, so they are interchangeable from the API's point of view.

There are no refresh tokens and no server-side revocation: a token stays valid until it expires. Keep lifetimes short and rotate the signing key to invalidate all outstanding tokens.

## Authorization (roles and policies)

| Policy | Rule | Applied to |
|---|---|---|
| `ProxyPolicy` | Authenticated user | Proxy routes whose `AuthorizationPolicy` is `ProxyPolicy` (the sample route) |
| `AdminOnly` | Role `admin` | `/_admin/users/*`, `/_admin/roles/*`, `/admin/proxy-config/*` |
| `[Authorize]` | Authenticated user | `GET /auth/me` |

Roles are ASP.NET Core Identity roles stored in the database. Two are seeded: `admin` and `gateway_user`. Any role created through `/_admin/roles` can be assigned to users, but only `admin` is checked by a built-in policy today. A proxy route with no `AuthorizationPolicy` is forwarded **without** authentication, so set a policy on every route that should be protected.

## Account protection

- **Lockout**: 5 failed password checks lock the account for 5 minutes (`/auth/token` counts failures).
- **Password policy**: minimum 8 characters, at least one digit and one lowercase letter.
- **Admin console session**: the admin JWT is kept in the server-side session, behind an HttpOnly cookie; it is not exposed to browser JavaScript. All state-changing forms use anti-forgery tokens.

## Bootstrap admin user

On every start, `IdentitySeed` creates the `admin` and `gateway_user` roles and, **only if no user with that user name exists**, an admin user from the `Seed:Admin` section:

| Key | Development default |
|---|---|
| `Seed:Admin:UserName` | `admin` |
| `Seed:Admin:Email` | `admin@local` |
| `Seed:Admin:Password` | `Pass_1234` |

Changing the configuration later does not change the password of an existing user; change it through Identity or recreate the database.

## Hardening checklist

Before exposing the gateway outside a local machine:

1. **Replace `Jwt:SigningKey`** with a random secret of at least 32 bytes, supplied through the environment rather than a committed file:
   ```bash
   # bash
   export Jwt__SigningKey="$(openssl rand -base64 48)"
   ```
   ```powershell
   # PowerShell
   $env:Jwt__SigningKey = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
   ```
2. **Override the bootstrap admin** (`Seed__Admin__UserName`, `Seed__Admin__Email`, `Seed__Admin__Password`) or change the password right after the first start.
3. **Use a real database secret**: the PostgreSQL connection string in `appsettings.json` is a placeholder (`Password=secret`); pass the real one with `Database__Postgres__ConnectionString`.
4. **Serve over HTTPS.** The API does not call `UseHttpsRedirection()` and sets `RequireHttpsMetadata = false` on the JWT handler. Terminate TLS in front of the gateway or enable HTTPS redirection, and point `GatewayApi:BaseUrl` of the admin console to an HTTPS address.
5. **Restrict Swagger.** `UseSwagger()` / `UseSwaggerUI()` are enabled in every environment; limit them to Development or protect them.
6. **Set `AllowedHosts`** to the real host names instead of `*`.
7. **Keep `/_admin` and `/admin` internal** (network rules or a separate listener) even though they require the `admin` role.
8. **Review route policies**: make sure every route stored in the database or in `reverseproxy.json` has an `AuthorizationPolicy` unless it is intentionally public.
9. **Apply migrations explicitly** outside Development (`dotnet ef database update`), since automatic migration only runs in Development.

## Data protection in the audit log

`TransactionLoggingMiddleware` is designed to avoid storing secrets:

- Request and response **bodies are never logged** (so passwords sent to `/auth/token` are not stored).
- Only allow-listed headers are stored (`TransactionLogging:AllowedHeaders`, default `x-correlation-id`, `x-request-id`, `user-agent`); the `Authorization` header is not in the list.
- Query-string values for the keys in `TransactionLogging:MaskQueryKeys` (default `password`) are replaced with `***`.
- Client IP and user agent **are** stored; treat the `GatewayTransactionLogs` table as personal data and define a retention policy.

## Reporting a vulnerability

Please do not open a public issue for security problems. Contact the maintainer privately through GitHub (for example with a private security advisory, if it is enabled on the repository).

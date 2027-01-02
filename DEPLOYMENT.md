# HBG CSM production deployment

This guide covers the ASP.NET Core 10 API, Blazor Server Web application,
PostgreSQL, private Cloudflare R2 storage and a trusted HTTPS reverse proxy.
It does not select a hosting provider or authorize a deployment. The Android
workflow remains separate. PostgreSQL is the only supported database provider.

## 1. Release prerequisites

- Apply the configuration, TLS, proxy, Data Protection, health, container,
  database maintenance and CI changes (Steps 64.2–64.13).
- Review the exact release commit; require a successful `CSM API and Web CI`
  run for that commit, including EF model consistency and vulnerability gates.
- Prepare an isolated staging deployment using Production settings. The CI
  smoke deployment uses Development and cannot establish production readiness.
- Provision a PostgreSQL server with verified TLS, private network access,
  protected backups, a runtime role for each service, and a separate role for
  authorized maintenance. Review actual privileges; Web needs key-ring access.
- Provision private R2 storage, HTTPS hostnames and certificates, a trusted
  proxy, and persistent volumes for existing API document and photo files.
- Resolve the legacy API Data Protection discriminator before upgrading an
  existing installation. Preserve all key records and decryption certificates.

## 2. Runtime configuration

Start with [API template](deploy/api.env.example) and
[Web template](deploy/web.env.example). Copy them outside the repository and
replace placeholders through a protected runtime secret store. Never pass
API-only JWT, R2 or SMTP credentials to Web. Do not put secrets in command
history, build arguments, image layers, or logs. Set ASPNETCORE_ENVIRONMENT
and DOTNET_ENVIRONMENT consistently to Production if both are defined.

| Setting | API | Web |
| --- | --- | --- |
| `Database__Provider=PostgreSQL` | Default | Default |
| `ConnectionStrings__DefaultConnection` or `DATABASE_URL` | Required | Required |
| `AllowedHosts` | API hostname and `127.0.0.1` for container probe | Web hostname and `127.0.0.1` for container probe |
| `Jwt__Issuer`, `Jwt__Audience`, `Jwt__SecretKey` | Required | Do not supply signing key |
| `R2__ServiceUrl`, `R2__AccessKeyId`, `R2__SecretAccessKey`, `R2__BucketName` | Required | Do not supply |
| `ApiSettings__BaseUrl` | Not required | Required HTTPS URL ending in `/api/` |
| `DataProtection__ApplicationName` | Explicit stable discriminator | `CSM.Web` (default) |
| `DataProtection__Certificate__Path` | Required | Required |
| `DataProtection__Certificate__Password` | If PFX is password-protected | If PFX is password-protected |
| `ReverseProxy__Enabled` | Enable only for trusted forwarding | Same |
| Database maintenance flags | All false in normal operation | Not used |

Use semicolon-separated AllowedHosts with no wildcard or ports. JWT access
lifetime is 1–60 minutes (default 15); refresh lifetime is 1–90 days (default
30). Generate an independent strong signing secret (at least 32 characters)
and plan rotation separately. R2 requires an HTTPS origin and a private bucket.
Google sign-in is optional (`Google__ClientId`). Gmail SMTP recovery is optional;
if configured, provide `GmailSmtp__SenderEmail`, `GmailSmtp__AppPassword` and
`PasswordReset__PublicWebUrl` together. Verify actual delivery and Google
origin settings in staging. An absent email configuration does not establish
working recovery. Browser clients calling the API directly need exact allowed
origins (`Cors__AllowedOrigins__0`, etc.). No wildcard CORS origins.

### PostgreSQL TLS

The explicit connection string takes precedence over DATABASE_URL. Prefer an
Npgsql string with `SSL Mode=VerifyFull` outside Development, for example:

```ini
Host=db.example.invalid;Port=5432;Database=csm;Username=csm_api;Password=REPLACE_ME;SSL Mode=VerifyFull;Root Certificate=/run/secrets/postgresql-ca.pem
```

This is a placeholder, not a usable credential. Use the real hostname matching
its certificate, read-only CA mounts or trusted system roots. For URLs use
`sslmode=verify-full` and optionally percent-encoded `sslrootcert`. Consult
[PostgreSQL TLS](POSTGRESQL-TLS.md) for design-time and pg_dump/pg_restore
behavior. Test trusted, untrusted and wrong-host certificates separately.
Never bypass TLS requirements by setting Development on a production database.

### Data Protection continuity

The services share the PostgreSQL DataProtectionKeys table. Mount the same
current RSA certificate and retained decryption certificates into both,
read-only, with access restricted to their runtime identities. Preserve
Web's `CSM.Web` discriminator and set the API's exact historical discriminator
(including a trailing separator) for existing protected data. For a new
installation only, a stable name such as `CSM.Api` is suitable. New keys are
certificate-encrypted; existing plaintext keys are not rewritten. Do not
revoke or delete old keys to force encryption. See [Data Protection](DATA-PROTECTION.md)
for continuity tests, certificate rotation, and rollback requirements.

### Reverse proxy

Terminate public HTTPS at the proxy, restrict backend listeners to the proxy
and authorized monitoring network, and enable WebSocket upgrades for Blazor.
Set `ReverseProxy__Enabled=true` and the actual `ReverseProxy__KnownProxies`
or canonical `ReverseProxy__KnownNetworks` for each service as needed. Use
semicolon-separated entries and the smallest forwarding limit that matches
the actual chain (default 1, maximum 5). Overwrite client forwarding headers
at the edge; preserve the validated Host. Do not enable the framework's
implicit forwarding switch. Confirm redirects, HSTS, header spoof rejection
and real client address resolution. See [reverse proxy guide](REVERSE-PROXY.md).

## 3. Build and verify images

Build from the repository root after reviewing CI results. Use the two
canonical Dockerfiles and immutable reviewed image digests for promotion.

```sh
docker build --pull -f CSM.Api-Dockerfile -t hbg-csm-api:local .
docker build --pull -f CSM.Web-Dockerfile -t hbg-csm-web:local .
bash deploy/check-container-images.sh
```

Both run non-root on internal port 8080; publish only through the private
proxy network. The API includes PostgreSQL 18 client utilities. The previous
PORT override and redundant Dockerfile paths are no longer used. Preserve API
`/app/App_Data` and `/app/wwwroot/uploads` as writable persistent storage;
provide protected writable temporary space for backup staging. Do not replace
existing uploads with empty volumes. Verify read-only filesystem flags,
permissions and native report generation before rollout. See
[container hardening](CONTAINER-HARDENING.md) and [CI gates](deploy/CI.md).

## 4. Controlled database maintenance

Use a maintenance window for schema or seed changes. Confirm the target
host, database and release. Back up the database, uploads, and key-ring
certificates separately; prove a restore on an isolated environment. Drain
API and Web replicas and background writers. Run exactly one API maintenance
job with the full release configuration, a protected maintenance connection,
and the explicitly authorized flags:

```ini
Database__MaintenanceMode=true
Database__ApplyMigrationsOnStartup=true
Database__InitializeOnStartup=true
```

Only enable the operations required by the release. The job applies requested
migrations, verifies migration history, optionally seeds, and exits without
serving HTTP. For first installation supply `CSM_BOOTSTRAP_ADMIN_PASSWORD`
through the secret store when initializing the bootstrap administrator
(`admin@csm.local`). Remove the secret afterwards. Verify the resulting seed
state and require the temporary password change. Never reset an existing
administrator or apply a new migration simply to pass a CI check.

Before starting normal API replicas, remove the maintenance connection and
bootstrap secret, and explicitly set all three flags false. Normal production
startup verifies migration history but does not migrate or seed. History
verification is not a full schema audit. See [database maintenance](DATABASE-MAINTENANCE.md).
The EF migrations project is `CSM.Infrastructure.PostgreSqlMigrations`;
historical provider migrations remain archived and excluded from compilation.

## 5. Start services and gate traffic

Start the API with normal runtime settings first, then Web after API readiness
is healthy. Configure the proxy for public HTTPS and route each service's
health paths correctly. Both services expose anonymous GET/HEAD endpoints:

| Endpoint | API | Web |
| --- | --- | --- |
| `/health/live` | Process liveness | Process liveness |
| `/health/ready` | PostgreSQL connectivity | PostgreSQL and API readiness |
| `/health` | Readiness alias | Readiness alias |

Healthy returns HTTP 200; unhealthy or degraded returns HTTP 503. Container
HEALTHCHECK uses liveness; use readiness to gate traffic. The probes bypass
backend HTTP redirection and do not require authentication. Restrict backend
access and protect health paths from unnecessary public traffic. A five-second
cooperative budget applies per dependency; allow transport cleanup in the
external timeout. See [health checks](HEALTH-CHECKS.md).

## 6. Release acceptance and rollback

Record evidence for each gate against the intended release and staging target:

- [ ] CI succeeds: Release build, EF model, complete harness, dependency and
  image scans, container identity, and health smoke checks.
- [ ] Both services and maintenance tools connect using verified PostgreSQL
  TLS; wrong-host and untrusted certificates fail.
- [ ] Existing MFA, Gmail challenges and Web protected data remain readable;
  certificate rotation and restart work without deleting historical keys.
- [ ] HTTPS, trusted forwarding, rate limiting and WebSocket operation work.
- [ ] Readiness fails safely during isolated API/database outages while
  liveness remains healthy where the process is running.
- [ ] Authorized document/photo access, report generation, R2, and enabled
  Google/SMTP integrations work with actual staging configuration.
- [ ] Backup and isolated restoration include database, files and all needed
  certificates; document recovery time, recovery point and rollback steps.
- [ ] Review tracked operational documents and secret exposure; ignore rules
  do not remove existing tracked files or purge Git history.
- [ ] Approve the production release, migration window, monitoring and owner.

The reported local baseline after Step 64.12 is 499 passed, 0 failed. This is
not evidence of live production or CI verification. Steps 64.6, 64.11 and
64.13 must be confirmed applied; image builds and production staging remain
unverified at documentation preparation. Do not promote until all applicable
release gates are satisfied. Rollback requires a compatible schema and key
ring, retained certificates, preserved files and a reviewed restore plan;
replacing images alone may be insufficient after a schema or key change.
Never restore over live data as a smoke test.

## Development

Use Development only with isolated local databases and development credentials.
Set the PostgreSQL connection, API JWT settings and Web API base URL through
local protected configuration. Local HTTP and configurable PostgreSQL TLS
remain supported. Database seeding defaults on in Development; migration is
opt-in. Keep temporary credentials and generated files outside source control.

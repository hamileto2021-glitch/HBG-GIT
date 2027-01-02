# API and Web health probes

Both services expose anonymous GET and HEAD probes:

| Path | API | Web |
| --- | --- | --- |
| `/health/live` | Process pipeline | Process pipeline |
| `/health/ready` | PostgreSQL connectivity | PostgreSQL and API readiness |
| `/health` | Readiness alias (existing response contract) | Readiness alias |

Healthy returns HTTP 200; degraded or unhealthy returns HTTP 503.
JSON is intentionally minimal; no exception details, credentials, URLs or
server versions are returned. Health responses are not cacheable. Liveness
runs no dependency checks. API startup already completes initialization before
listening, so no separate initialization flag is required for this version.
Database connectivity does not prove the schema, R2, email or payment gateways
are usable. The readiness checks have a five-second cooperative cancellation
budget per dependency; this is not a hard real-time deadline. Configure an
external probe timeout allowing for cancellation/transport cleanup.

The Web probe resolves `../health/ready` relative to `ApiSettings:BaseUrl`
(e.g. `https://api.example.test/api/` -> `https://api.example.test/health/ready`).
It checks HTTP 200 and the expected JSON contract, limits response size to
4096 bytes and does not follow redirects or attach user credentials. It uses
a dedicated HTTP handler rather than the interactive circuit client.

Health GET/HEAD requests are handled before HTTPS redirection and application
authentication, so private backend HTTP probes work without redirects. The
trusted proxy and HSTS middleware still execute first. Restrict backend ports
and health paths to the monitoring network or proxy as appropriate. Do not
expose internal HTTP ports publicly; use HTTPS at the edge. All other requests
continue through the normal middleware pipeline.

Example local verification while API and Web are running in Development:

    curl -i http://127.0.0.1:5065/health/live
    curl -i http://127.0.0.1:5065/health/ready
    curl -i http://127.0.0.1:7051/health/live
    curl -i http://127.0.0.1:7051/health/ready

Use an isolated test environment to simulate dependency failures. Stop the
isolated API and confirm Web liveness stays 200 while readiness becomes 503.
Test a database failure on a disposable database or separate test instance;
never interrupt the operational database to test probes. The automated tests
exercise the middleware with synthetic health checks and a stub HTTP handler,
not a live network outage. No migration or new runtime secret is required.

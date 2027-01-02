# PostgreSQL transport security

Outside Development, both services and the design-time factory require
certificate and hostname verification (`SSL Mode=VerifyFull`). PostgreSQL
connections in Development retain their existing configurable SSL mode.
Set DOTNET_ENVIRONMENT or ASPNETCORE_ENVIRONMENT explicitly for migration
commands; the factory defaults to Production when neither is configured.
Never use Development against a production database.

Example connection format (place real values in protected runtime secrets):

    Host=db.example.invalid;Port=5432;Database=csm;Username=csm;Password=REPLACE_ME;SSL Mode=VerifyFull;Root Certificate=/run/secrets/postgresql-ca.pem

Alternatively use a PostgreSQL URL with `sslmode=verify-full` and optional
percent-encoded `sslrootcert`. For other options, use an Npgsql connection
string instead. Unknown URL query parameters are rejected outside Development.

Use a CA file mounted read-only into each service, or omit Root Certificate
and PGSSLROOTCERT to use operating-system trusted roots. An explicit CA path
can also be supplied as PGSSLROOTCERT. Do not set PGSSLROOTCERT=system for
Npgsql; when no CA file is provided the API sets that value only for its
PostgreSQL client 18 subprocesses. Do not copy private keys into images.
The PostgreSQL server certificate must match the configured hostname.
GSS session encryption is disabled outside Development so it cannot replace
TLS. Unix-domain sockets are not allowed outside Development.

The backup service supplies the same SSL mode and CA path to pg_dump and
pg_restore. This does not implement mutual TLS client certificate forwarding
or certificate revocation policies. Verify backup/restore against an isolated
TLS-enabled staging database. Do not restore over live production data.

The configuration tests do not establish successful TLS negotiation. Before
release, verify both services and the migration job connect with a trusted
certificate, and fail with an untrusted certificate or wrong hostname.
Verify the backup utility uses the intended database and CA as well.

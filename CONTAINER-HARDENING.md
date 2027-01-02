# Container build and runtime hardening

Use Docker from the repository root. Step 64.6 ignore rules and Step 64.10
health endpoints are prerequisites. Do not build from a different context.
Only two Dockerfiles are maintained: `CSM.Api-Dockerfile` and
`CSM.Web-Dockerfile`. Update any external build configuration that refers to
`Dockerfile` or the deleted `src/*-Dockerfile` paths.

## Build and image checks

```sh
docker build --pull -f CSM.Api-Dockerfile -t hbg-csm-api:local .
docker build --pull -f CSM.Web-Dockerfile -t hbg-csm-web:local .
bash deploy/check-container-images.sh
```

The images use .NET 10 Ubuntu 24.04 (Noble), with PostgreSQL 18 command-line
client tools in the API image only. They run under the base image's non-root
`app` identity. Base image and APT versions can advance; lock reviewed image
digests in deployment configuration if reproducibility is required.

## Runtime configuration

Both containers listen on HTTP port 8080 internally by default. Map host ports
or use a private network and a trusted TLS-terminating proxy. Do not expose
backend ports publicly. The old `PORT` variable is no longer used. Keep
`ASPNETCORE_HTTP_PORTS=8080` and do not override the listener with
`ASPNETCORE_URLS` unless you also override the container health check.
Include `127.0.0.1` in each application's semicolon-separated `AllowedHosts`
list alongside its real hostname so the loopback health check is permitted.
The reverse proxy must route `/health/ready` to the appropriate service when
external readiness monitoring is used.

Inject database settings, certificates and application secrets at runtime,
not via build arguments, Dockerfile ENV instructions, or image layers.
Use distinct API and Web settings. Certificate mounts must be readable by
`app`, read-only, and accessible to no unnecessary principals. If both
services share the Data Protection key ring, preserve the configured
application discriminators and compatible decryption certificate set.
The health check probes liveness only; readiness is `/health/ready`.
Use readiness for traffic gating. Docker HEALTHCHECK alone does not restart
unhealthy containers.

## Persistent files and read-only filesystems

PostgreSQL remains external to both containers. Do not embed database files
or dumps. API also currently writes documents beneath `/app/wwwroot/uploads`
and progress photos beneath `/app/App_Data`. The latter also supports moving
legacy photos from the uploads directory. Mount both locations as persistent
writable volumes for the API. Preserve and migrate existing files before
switching images; ignore rules are not a migration mechanism. For multiple
API replicas, provide shared storage with correct consistency semantics or
migrate these local file services to object storage before scaling.

The image creates these directories with `app` ownership. For existing
volumes and bind mounts, independently provision correct permissions for
the image's actual UID/GID; do not make them world-writable. The image smoke
check prints the identity. Protect volume backups as sensitive data.
API backup/restore stages dumps in `/tmp`, so provide sufficient capacity.
Web uses no operational upload directory. Both may need writable `/tmp`.

Example optional Docker run hardening flags (combine with the actual runtime
settings, secrets, private network and applicable API volumes):

```sh
--read-only --cap-drop=ALL --security-opt=no-new-privileges:true \
--tmpfs /tmp:rw,nosuid,nodev,mode=1777
```

For API additionally mount persistent volumes at `/app/App_Data` and
`/app/wwwroot/uploads`. Do not use a temporary filesystem for these paths.
The size and placement of `/tmp` must accommodate database backups and
restore uploads; use a protected writable disk mount instead if necessary.
The process receives SIGTERM directly; allow sufficient shutdown time for
active requests and Blazor circuits (for example `--stop-timeout 30`).
Validate the full app with these flags before enabling them in production;
image smoke checks cannot prove all application or native-library paths work.

## Verification boundary

The smoke script starts only short-lived shell processes with no network or
application credentials. It checks image identity, executable availability,
expected upload directory permissions, and the absence of known local
configuration files and seeded upload files. It does not start the API or
Web, verify PostgreSQL connectivity, validate the private certificate
mounts, or prove every possible secret is absent. Test real liveness,
readiness, uploads, report generation and backup/restore against a disposable
PostgreSQL environment before deployment. Do not run restore against
production during image verification.

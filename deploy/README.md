# Runtime configuration templates

`api.env.example` and `web.env.example` contain placeholders only. Copy each
file outside the repository to a protected location and supply the real
values using your deployment secret store or restricted environment files.
Use separate service environments; never pass API-only secrets to Web.
Do not bake secrets into Docker images, use Docker build arguments for them,
or print populated environment files in logs.

Both services use PostgreSQL with mandatory VerifyFull TLS outside Development.
Normal production API startup must have all three database maintenance flags
false; use a controlled one-shot maintenance job for authorized writes.
The API bootstrap password is permitted only during initialization outside
Development. Remove it from the runtime environment afterwards.
Both services require certificate protection for newly generated keys outside
Development. Preserve the exact historical API discriminator and Web CSM.Web.
Configure proxy trust explicitly; do not enable implicit forwarding.
See [deployment guide](../DEPLOYMENT.md) for configuration and release gates.

Environment-specific appsettings files, environment files, private keys,
archives and operational uploads are excluded from Docker build contexts.
The shared appsettings.json files are retained. Ignore rules are preventive,
not a secret scanner: they do not remove already tracked files or erase Git
history. Review tracked sensitive material and rotate exposed credentials if
found. Do not commit customer documents, production data, or database backups.

Existing local uploads are not copied into container images. Before deploying
existing installations, verify that required documents and photos have been
migrated to private persistent storage and remain accessible through authorized
application workflows. Do not delete local or tracked originals until verified.

Use protected, separate backup storage; do not place PostgreSQL data directories
or backups inside the source tree. Keep any plain SQL database export outside
the source tree as well. Historical tracked SQL scripts are not blanket-ignored.

These templates are not deployment manifests and do not select a hosting provider.

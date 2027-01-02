# Data Protection key security

The API and Web retain the existing PostgreSQL DataProtectionKeys table.
Outside Development, both require a current certificate for encrypting newly
created Data Protection keys. The key lifetime remains 90 days. Development
without certificate configuration keeps the previous behavior. No schema change
or automatic key-ring rewrite is performed.

## Preserve the discriminator before upgrading

The Web discriminator remains exactly `CSM.Web`. Previously the API used the
framework's default content-root-based discriminator. Before replacing an
existing API deployment, obtain the actual old discriminator (including any
trailing separator) from `IOptions<DataProtectionOptions>.Value.ApplicationDiscriminator`
in the old running host or an identically configured staging instance. Set
`DataProtection__ApplicationName` to that exact value. Do not assume the value
is `CSM.Api`, and do not trim a trailing slash. For a new installation with no
existing protected data, choose a stable unique name such as `CSM.Api`.
All API replicas must use the same discriminator. Changing it can make MFA
state, Gmail challenges and other protected data unreadable. Do not deploy
until continuity has been tested on a copy of the existing database.

## Runtime settings

Both services share the same physical key ring and must have the same current
and retained decryption certificates. Application names isolate normal
Data Protection payloads but do not constitute a security boundary against
someone with access to the shared keys. Use distinct database credentials
and least privileges as appropriate; do not share the database between
unrelated installations or environments.

    DataProtection__Certificate__Path=/run/secrets/csm-dp-current.pfx
    DataProtection__Certificate__Password=REPLACE_WITH_RUNTIME_SECRET
    DataProtection__PreviousCertificates__0__Path=/run/secrets/csm-dp-previous.pfx
    DataProtection__PreviousCertificates__0__Password=REPLACE_WITH_RUNTIME_SECRET

The previous certificate entries are optional. API also requires the exact
application name described above; Web does not require a name setting.
Use absolute paths, mount PFX files read-only, and restrict their permissions
to the runtime identity. Use a dedicated RSA certificate with private key
(at least 2048 bits), currently valid for new encryption and with key
encipherment usage when specified. An expired previous certificate can still
be used for decryption. Keep PFX files and passwords outside source control,
container images and database backup archives. Back them up separately in
protected storage. The PFX password can be omitted for a passwordless PFX,
but use protected password-bearing PFX files for deployments.

## Rotation and legacy keys

Before switching current certificates, distribute the new and all retained
certificates as decryption certificates to every replica of both services.
Then roll out the new current certificate while retaining the old one in
PreviousCertificates. Never delete a decryption certificate while data or
backups may need keys encrypted with it. Certificate protection applies only
when a new key is persisted; existing plaintext key records remain plaintext
and may remain active. Do not delete or revoke them to force encryption:
long-lived MFA state may depend on them. Review a separately tested key
migration and database-at-rest protection before claiming full encryption
of the historical key ring. This patch does not perform that migration or
force a new key at startup. A rollback must still be able to decrypt any
newly encrypted keys; restoring old binaries alone may not be sufficient.

Before release, validate old MFA and Gmail-protected state, Web protected
browser storage, restarts, multi-instance operation, rotation and isolated
backup restoration. Unit tests use temporary file-backed key rings rather
than the production PostgreSQL table. Never test by deleting live keys.

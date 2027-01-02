# Controlled PostgreSQL database maintenance

Normal non-Development API startup verifies the migration history against the
release's PostgreSQL migration assembly. It performs neither migrations nor
reference-data seeding. The Web process remains non-migrating. Development
retains its existing default of seeding at startup, with migrations opt-in.

Run maintenance as a single, explicitly authorized API process with the same
release and target PostgreSQL database. It applies migrations (if requested),
verifies migration history, initializes reference data (if requested), and
exits without starting HTTP or hosted services. Configuration validation,
including TLS, Data Protection, JWT and storage settings, still applies.

## Before a release

1. Confirm the database host, database name, and release; make and verify a
   recoverable backup, including Data Protection certificates and any local
   operational files. Keep secrets out of command history and logs.
2. Stop/drain all API and Web replicas and background writers. Run exactly one
   maintenance job. Use a protected maintenance connection with the necessary
   schema and data privileges; do not grant DDL privileges to the normal
   runtime database role just to run migrations.
3. On first installation and after releases that change reference-data seeds,
   explicitly initialize. The initializer can add system roles, permissions,
   administrator role assignments and catalog records. Review its changes first.
   The existing bootstrap administrator is admin@csm.local. Supply a strong
   temporary bootstrap password through a protected secret only if required.
4. Verify successful job exit, schema and seed state before restarting services.
   Remove the bootstrap password and maintenance flags from runtime settings.

Example (API container or published DLL, with other required configuration
already securely injected):

    Database__MaintenanceMode=true \
    Database__ApplyMigrationsOnStartup=true \
    Database__InitializeOnStartup=true \
    dotnet CSM.Api.dll

For a seed-only job set ApplyMigrationsOnStartup=false. For a migration-only
job set InitializeOnStartup=false. Neither action is implicitly enabled in
maintenance mode, even in Development. Both actions false is rejected.

Normal production API settings:

    Database__MaintenanceMode=false
    Database__ApplyMigrationsOnStartup=false
    Database__InitializeOnStartup=false

Never include CSM_BOOTSTRAP_ADMIN_PASSWORD in normal production configuration.
A normal runtime connection still needs access to migration history and
application tables, including writes required by the application and Data
Protection. Provision these database permissions separately.

## Failure and concurrency boundaries

PostgreSQL migrations use the EF Core migration mechanism. Seeding is performed
inside the existing transaction, with a PostgreSQL transaction-level advisory
lock shared by cooperating CSM seeders. This does not serialize external tools
or the entire migration-plus-seeding job; maintenance remains a single-job
operation with application traffic stopped. Migrations and seeding are separate
transactions: if initialization fails after migration succeeds, the migration
can remain applied. Inspect the failure and rerun the required maintenance step
only after verification. Do not automatically roll back or restore production.

Migration history equality is not a physical schema audit and does not prove
reference-data completeness. Verify seeds, API/Web health and functional access
before opening traffic. Test installation and upgrade on a disposable PostgreSQL
database before any production use. The policy regression tests use simulated
operations, not an actual migration or concurrent seed run.

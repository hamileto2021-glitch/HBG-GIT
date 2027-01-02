# API and Web continuous integration

The `CSM API and Web CI` GitHub Actions workflow runs on pull requests to main,
pushes to main, and manual dispatch. It uses a GitHub-hosted Ubuntu 24.04 runner,
.NET 10 and a disposable PostgreSQL 18 service. The existing Android workflow
is unchanged. No image is published and no deployment occurs.

## Gates

1. Restore the solution and test harness with NuGet Audit enabled for direct and
   transitive dependencies. NU1903/NU1904 (high/critical) and NU1900/NU1905
   (audit access/coverage problems) are errors; lower severity advisories are
   still reported. Review any findings rather than disabling the gate.
2. Build the solution and harness in Release. Run EF Core 10.0.10's pending-model
   check against the PostgreSQL migrations project and API startup project.
3. Run the API in one-shot database maintenance mode to migrate and seed the
   disposable database. The harness uses its existing fixed loopback database
   and username; Npgsql obtains the test password from PGPASSWORD. The literal
   passwords and JWT key are intentionally public CI fixtures, not credentials
   to any other environment. Development is used only for this isolated test.
4. Run the full existing regression harness, preserving its failure exit code.
5. Build both canonical container images and run the Step 64.11 image smoke
   checks. Start the images in the isolated service network, with host HTTP
   ports bound to loopback. Probe all six health URLs and Docker health status;
   tear down both application containers at the end of the smoke test.
6. Scan both image archives with Trivy, failing on high or critical known
   vulnerabilities. The scanner receives archives and a cache directory, not
   the Docker socket. Scanner errors also fail the job.

The workflow needs Steps 64.6 through 64.12 already applied, including the
canonical Dockerfiles and `deploy/check-container-images.sh`. No new repository
secrets or cloud credentials are necessary. Workflow permissions are read-only
and checkout credentials are not persisted. Do not move the workflow to a
production-connected self-hosted runner or change it to pull_request_target.

## First execution

Review the patch, commit and push through your normal authorized process. Open
GitHub Actions and inspect the `verify` job. A green run verifies a disposable
Development deployment, not production TLS, certificate provisioning, proxy
configuration, external integrations, or live infrastructure. A failed EF
snapshot check must be investigated, not bypassed or fixed by generating an
unreviewed migration. The current test baseline is 499 passing cases, but the
workflow relies on the harness exit code rather than a fixed test count.

To make CI mandatory, configure a branch ruleset requiring the `verify` status
check after the first successful run. This patch does not change GitHub settings.
Action, base image, database and scanner tags are version-selected but mutable;
review/pin trusted digests or full action commit SHAs for stricter reproducibility.
Update reviewed versions and address vulnerability findings before release.
Production deployment and promotion remain separate, explicitly authorized work.

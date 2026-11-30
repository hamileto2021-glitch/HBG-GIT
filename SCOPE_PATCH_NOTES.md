# CSM company and site scope patch

This archive contains a coordinated source update for the HBG Construction Site Management repository.

## Scope rules applied

- SuperAdmin is global across companies and sites. Its `CompanyId` remains null.
- No `Guid.Empty` placeholder is used as a company ID.
- Company-bound users continue to require a valid company.
- Active `UserSiteAccess` assignments narrow site-scoped access.
- CompanyAdmin, Accountant, and SiteManager retain company-wide site access when they have no active site assignments; active assignments narrow them to those sites.
- Other roles without a company-wide site role require active site assignments to access site-scoped records.
- Actor lookups load roles independently of global query filters and exclude inactive/deleted users and deleted roles.
- Soft-delete and active-site checks are retained where query filters are bypassed.

## Main implementation areas

- Shared `UserSiteScope` resolver for active site assignments and site-access checks.
- Employee, equipment, procurement, inventory, finance, HR, compliance, project progress, and reporting/dashboard service scope checks.
- Equipment fuel logs, hour logs, timesheets, utilization, daily progress task entries, and task resource assignments now use the authenticated user and enforce company/site scope.
- Stock transfers now derive company ownership from source/destination stock and validate both sites.
- Shift, vendor, and payment creation now carry/derive an explicit company ID for SuperAdmin creation flows.
- Compliance and audit queries support a null company scope for global SuperAdmin access.
- Personal data export is user-scoped and works for a SuperAdmin whose CompanyId is null.
- Audit records for employee/payroll operations use the affected record's CompanyId.

## Explicitly untouched project files

The following six files were compared against the uploaded source archive and remain byte-for-byte unchanged:

- `DailyProgressPhotoService.cs`
- `DailySiteDiaryService.cs`
- `ProjectDelayService.cs`
- `ProjectMilestoneService.cs`
- `WbsTaskService.cs`
- `ProjectDataAccess.cs`

## Remaining design limitations

- `ReportingService` still assumes a single company ID for its consolidated report calculations. A global SuperAdmin report needs an explicit all-company aggregation design or a selected-company workflow; this patch does not assign SuperAdmin to a company to work around it.
- `PrivacyDataRequests` still uses a company-required tenant entity. A SuperAdmin with no CompanyId cannot create a company-scoped privacy request until that data model is redesigned to support a nullable/global request scope.
- Some company settings operations remain company-specific; use the company lookup/by-company workflow for selecting a company rather than assigning SuperAdmin a CompanyId.

## Validation status

Static source checks performed:

- 89 source files differ from the uploaded archive.
- 53 `GetActorAsync` methods checked for filter-independent actor lookup, role loading, active status, and soft-delete checks; all passed.
- No incorrect `Administrator`-as-`SuperAdmin` role checks found in `IsSuperAdmin` methods.
- No `Guid.Empty` company-ID sentinels found.
- All six excluded project files verified unchanged.
- C# structural delimiter checks passed.

**A .NET SDK was not available in the packaging environment, so no build or runtime test was run.** Run these commands in Termux after replacing the repository files:

```bash
cd "/mnt/sdcard/HBG GIT"
dotnet build src/CSM.Api/CSM.Api.csproj --no-restore
dotnet build src/CSM.Web/CSM.Web.csproj --no-restore
```

Do not treat the patch as build-verified until both builds complete successfully.

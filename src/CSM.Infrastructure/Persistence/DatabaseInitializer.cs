using CSM.Application.Common.Security;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Subscriptions;
using CSM.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CSM.Infrastructure.Persistence;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(
        IServiceProvider serviceProvider,
        CancellationToken cancellationToken = default)
    {
        await using var scope = serviceProvider.CreateAsyncScope();

        var dbContext =
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var passwordHasher =
            scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var configuration =
            scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var logger = scope.ServiceProvider
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger(nameof(DatabaseInitializer));

        try
        {
            var executionStrategy = dbContext.Database.CreateExecutionStrategy();

            await executionStrategy.ExecuteAsync(async () =>
            {
                // A retry must not reuse entities tracked by a rolled-back attempt.
                dbContext.ChangeTracker.Clear();
                await using var transaction = await dbContext.Database
                    .BeginTransactionAsync(cancellationToken);

                // Serialize all cooperating CSM seeders in this PostgreSQL database.
                // The transaction releases this lock on commit, rollback or disconnect.
                await dbContext.Database.ExecuteSqlRawAsync(
                    "SELECT pg_advisory_xact_lock(6842190127314721)",
                    cancellationToken);

                await SeedRolesAsync(dbContext, cancellationToken);

                await SeedSuperAdminAsync(
                    dbContext,
                    passwordHasher,
                    configuration["CSM_BOOTSTRAP_ADMIN_PASSWORD"],
                    cancellationToken);

                await SeedRolePermissionsAsync(dbContext, cancellationToken);
                await SeedGranularRolePermissionsAsync(dbContext, cancellationToken);
                await SeedSubscriptionCatalogAsync(dbContext, cancellationToken);

                await transaction.CommitAsync(cancellationToken);
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("Database initialization was canceled.");
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Database initialization failed during startup.");
            throw;
        }
    }

    private static async Task SeedSubscriptionCatalogAsync(
        ApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var planDefinitions = new[]
        {
            (Code: "STARTER", Name: "Starter", Description: "Core construction management features.", SortOrder: 1),
            (Code: "PROFESSIONAL", Name: "Professional", Description: "Advanced construction management features.", SortOrder: 2),
            (Code: "ENTERPRISE", Name: "Enterprise", Description: "Advanced features, custom workflows, and priority support.", SortOrder: 3)
        };

        var featureDefinitions = new[]
        {
            (Code: "COMPANY_SITE_MANAGEMENT", Name: "Company and Site Management", Category: "Operations", Description: "Manage companies, business units, and construction sites.", SortOrder: 1),
            (Code: "PROJECTS_DAILY_PROGRESS", Name: "Projects and Daily Progress", Category: "Operations", Description: "Manage projects, tasks, and daily progress.", SortOrder: 2),
            (Code: "EMPLOYEES_ATTENDANCE", Name: "Employees and Attendance", Category: "Workforce", Description: "Manage employees, assignments, and attendance.", SortOrder: 3),
            (Code: "MATERIALS_INVENTORY", Name: "Materials and Inventory", Category: "Operations", Description: "Manage materials, stock, and inventory movements.", SortOrder: 4),
            (Code: "PROCUREMENT_PURCHASE_ORDERS", Name: "Procurement and Purchase Orders", Category: "Operations", Description: "Manage procurement and purchase orders.", SortOrder: 5),
            (Code: "SAFETY_COMPLIANCE", Name: "Safety and Compliance", Category: "Compliance", Description: "Manage safety incidents, inspections, and permits.", SortOrder: 6),
            (Code: "EQUIPMENT_MANAGEMENT", Name: "Equipment Management", Category: "Operations", Description: "Manage equipment, utilization, and maintenance.", SortOrder: 7),
            (Code: "FINANCE_BUDGETING", Name: "Finance and Budgeting", Category: "Finance", Description: "Manage expenses, budgets, and financial reporting.", SortOrder: 8),
            (Code: "PAYROLL", Name: "Payroll", Category: "Workforce", Description: "Manage payroll operations.", SortOrder: 9),
            (Code: "REPORTS_DASHBOARDS", Name: "Reports and Dashboards", Category: "Reporting", Description: "Access operational reports and dashboards.", SortOrder: 10),
            (Code: "AUDIT_COMPLIANCE_REPORTING", Name: "Audit and Compliance Reporting", Category: "Compliance", Description: "Access audit trails and compliance reporting.", SortOrder: 11),
            (Code: "CUSTOM_WORKFLOWS_CONFIGURATION", Name: "Custom Workflows and Configuration", Category: "Administration", Description: "Configure custom workflows and enterprise settings.", SortOrder: 12),
            (Code: "PRIORITY_SUPPORT", Name: "Priority Support", Category: "Support", Description: "Receive priority customer support.", SortOrder: 13)
        };

        var plans = await dbContext.SubscriptionPlans
            .IgnoreQueryFilters()
            .ToListAsync(cancellationToken);

        foreach (var definition in planDefinitions)
        {
            if (plans.Any(x => x.Code == definition.Code))
                continue;

            var plan = new SubscriptionPlan
            {
                Code = definition.Code,
                Name = definition.Name,
                Description = definition.Description,
                IsActive = true,
                SortOrder = definition.SortOrder
            };

            dbContext.SubscriptionPlans.Add(plan);
            plans.Add(plan);
        }

        var features = await dbContext.SubscriptionFeatures
            .IgnoreQueryFilters()
            .ToListAsync(cancellationToken);

        foreach (var definition in featureDefinitions)
        {
            if (features.Any(x => x.Code == definition.Code))
                continue;

            var feature = new SubscriptionFeature
            {
                Code = definition.Code,
                Name = definition.Name,
                Description = definition.Description,
                Category = definition.Category,
                IsActive = true,
                SortOrder = definition.SortOrder
            };

            dbContext.SubscriptionFeatures.Add(feature);
            features.Add(feature);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        var planByCode = plans.ToDictionary(x => x.Code, StringComparer.Ordinal);
        var featureByCode = features.ToDictionary(x => x.Code, StringComparer.Ordinal);

        var mappings = new List<(string PlanCode, string FeatureCode, bool Enabled, string? Level)>();

        var coreFeatures = new[]
        {
            "COMPANY_SITE_MANAGEMENT",
            "PROJECTS_DAILY_PROGRESS",
            "EMPLOYEES_ATTENDANCE",
            "MATERIALS_INVENTORY",
            "PROCUREMENT_PURCHASE_ORDERS",
            "SAFETY_COMPLIANCE"
        };

        foreach (var planCode in new[] { "STARTER", "PROFESSIONAL", "ENTERPRISE" })
        {
            foreach (var featureCode in coreFeatures)
                mappings.Add((planCode, featureCode, true, null));
        }

        var tieredFeatures = new[]
        {
            "EQUIPMENT_MANAGEMENT",
            "FINANCE_BUDGETING",
            "PAYROLL",
            "REPORTS_DASHBOARDS"
        };

        foreach (var featureCode in tieredFeatures)
        {
            mappings.Add(("STARTER", featureCode, true, "basic"));
            mappings.Add(("PROFESSIONAL", featureCode, true, "advanced"));
            mappings.Add(("ENTERPRISE", featureCode, true, "advanced"));
        }

        mappings.Add(("STARTER", "AUDIT_COMPLIANCE_REPORTING", false, null));
        mappings.Add(("PROFESSIONAL", "AUDIT_COMPLIANCE_REPORTING", true, "basic"));
        mappings.Add(("ENTERPRISE", "AUDIT_COMPLIANCE_REPORTING", true, "advanced"));

        mappings.Add(("STARTER", "CUSTOM_WORKFLOWS_CONFIGURATION", false, null));
        mappings.Add(("PROFESSIONAL", "CUSTOM_WORKFLOWS_CONFIGURATION", false, null));
        mappings.Add(("ENTERPRISE", "CUSTOM_WORKFLOWS_CONFIGURATION", true, null));

        mappings.Add(("STARTER", "PRIORITY_SUPPORT", false, null));
        mappings.Add(("PROFESSIONAL", "PRIORITY_SUPPORT", false, null));
        mappings.Add(("ENTERPRISE", "PRIORITY_SUPPORT", true, null));

        var existingMappings = await dbContext.SubscriptionPlanFeatures
            .IgnoreQueryFilters()
            .ToListAsync(cancellationToken);

        foreach (var mapping in mappings)
        {
            var plan = planByCode[mapping.PlanCode];
            var feature = featureByCode[mapping.FeatureCode];

            if (existingMappings.Any(x =>
                    x.SubscriptionPlanId == plan.Id &&
                    x.SubscriptionFeatureId == feature.Id))
            {
                continue;
            }

            var configurationJson = mapping.Level switch
            {
                "basic" => """{"level":"basic"}""",
                "advanced" => """{"level":"advanced"}""",
                _ => null
            };

            dbContext.SubscriptionPlanFeatures.Add(new SubscriptionPlanFeature
            {
                SubscriptionPlanId = plan.Id,
                SubscriptionFeatureId = feature.Id,
                IsEnabled = mapping.Enabled,
                ConfigurationJson = configurationJson
            });
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task SeedRolesAsync(
        ApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        foreach (var roleName in AppRoles.All)
        {
            var normalizedName = roleName.ToUpperInvariant();

            var exists = await dbContext.Roles.AnyAsync(
                x => x.NormalizedName == normalizedName,
                cancellationToken);

            if (exists)
                continue;

            dbContext.Roles.Add(new Role
            {
                Name = roleName,
                NormalizedName = normalizedName,
                Description = $"{roleName} system role",
                IsSystemRole = true
            });
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task SeedSuperAdminAsync(
        ApplicationDbContext dbContext,
        IPasswordHasher passwordHasher,
        string? bootstrapPassword,
        CancellationToken cancellationToken)
    {
        const string email = "admin@csm.local";
        var normalizedEmail = email.ToUpperInvariant();

        var user = await dbContext.Users
            .Include(x => x.UserRoles)
            .SingleOrDefaultAsync(
                x => x.NormalizedEmail == normalizedEmail,
                cancellationToken);

        if (user is null)
        {
            if (string.IsNullOrWhiteSpace(bootstrapPassword))
            {
                throw new InvalidOperationException(
                    "Set CSM_BOOTSTRAP_ADMIN_PASSWORD before initializing a new database.");
            }

            user = new User
            {
                Email = email,
                NormalizedEmail = normalizedEmail,
                FirstName = "System",
                LastName = "Administrator",
                PasswordHash = passwordHasher.Hash(bootstrapPassword),
                IsActive = true,
                MustChangePassword = true
            };

            dbContext.Users.Add(user);
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        var superAdminRole = await dbContext.Roles.SingleAsync(
            x => x.NormalizedName == AppRoles.SuperAdmin.ToUpperInvariant(),
            cancellationToken);

        var assigned = await dbContext.UserRoles.AnyAsync(
            x => x.UserId == user.Id && x.RoleId == superAdminRole.Id,
            cancellationToken);

        if (!assigned)
        {
            dbContext.UserRoles.Add(new UserRole
            {
                UserId = user.Id,
                RoleId = superAdminRole.Id
            });

            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private static async Task SeedRolePermissionsAsync(
        ApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var roles = await dbContext.Roles
            .ToDictionaryAsync(x => x.Name, cancellationToken);
        var existingPermissions = await dbContext.RolePermissions
            .Select(x => new { x.RoleId, x.Permission })
            .ToHashSetAsync(cancellationToken);

        void Grant(string roleName, params Permission[] permissions)
        {
            if (!roles.TryGetValue(roleName, out var role))
                return;

            foreach (var permission in permissions.Distinct())
            {
                if (!existingPermissions.Add(new { RoleId = role.Id, Permission = permission }))
                    continue;

                dbContext.RolePermissions.Add(new RolePermission
                {
                    RoleId = role.Id,
                    Permission = permission
                });
            }
        }

        Grant(AppRoles.Administrator, Enum.GetValues<Permission>());

        Grant(AppRoles.ProjectManager,
            Permission.UsersView,
            Permission.SitesView,
            Permission.SitesManage,
            Permission.HRView,
            Permission.FinanceView,
            Permission.FinanceApprove,
            Permission.ProcurementView,
            Permission.ProcurementManage,
            Permission.ComplianceView,
            Permission.ReportsView);

        Grant(AppRoles.SiteEngineer,
            Permission.SitesView,
            Permission.ProcurementView,
            Permission.ComplianceView,
            Permission.ReportsView);

        Grant(AppRoles.Storekeeper,
            Permission.ProcurementView,
            Permission.ProcurementManage);

        Grant(AppRoles.ProcurementOfficer,
            Permission.ProcurementView,
            Permission.ProcurementManage,
            Permission.ReportsView);

        Grant(AppRoles.HrOfficer,
            Permission.HRView,
            Permission.HRManage,
            Permission.ReportsView);

        Grant(AppRoles.FinanceOfficer,
            Permission.FinanceView,
            Permission.FinanceApprove,
            Permission.ReportsView);

        Grant(AppRoles.EquipmentManager,
            Permission.ReportsView,
            Permission.SitesView);

        Grant(AppRoles.SafetyOfficer,
            Permission.ComplianceView,
            Permission.ComplianceManage,
            Permission.ReportsView);

        Grant("Viewer",
            Permission.UsersView,
            Permission.SitesView,
            Permission.ReportsView);

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static async Task SeedGranularRolePermissionsAsync(
        ApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var roles = await dbContext.Roles
            .ToDictionaryAsync(x => x.Name, cancellationToken);
        var existingPermissions = await dbContext.RoleGranularPermissions
            .Select(x => new { x.RoleId, x.Permission })
            .ToHashSetAsync(cancellationToken);

        void Grant(
            string roleName,
            params GranularPermission[] permissions)
        {
            if (!roles.TryGetValue(roleName, out var role))
                return;

            foreach (var permission in permissions.Distinct())
            {
                if (!existingPermissions.Add(new { RoleId = role.Id, Permission = permission }))
                    continue;

                dbContext.RoleGranularPermissions.Add(
                    new RoleGranularPermission
                    {
                        RoleId = role.Id,
                        Permission = permission
                    });
            }
        }

        Grant(
            AppRoles.SuperAdmin,
            Enum.GetValues<GranularPermission>());

        Grant(
            AppRoles.Administrator,
            Enum.GetValues<GranularPermission>());

        Grant(
            AppRoles.CompanyAdmin,
            Enum.GetValues<GranularPermission>());

        Grant(
            AppRoles.ProjectManager,
            GranularPermission.Sites_View,
            GranularPermission.Sites_Manage,
            GranularPermission.Projects_View,
            GranularPermission.Projects_Manage,
            GranularPermission.Projects_DailyProgress_View,
            GranularPermission.Projects_DailyProgress_Create,
            GranularPermission.HRM_Employee_View,
            GranularPermission.HRM_SiteAssignment_View,
            GranularPermission.HRM_Attendance_View,
            GranularPermission.HRM_Attendance_Submit,
            GranularPermission.HRM_Leave_View,
            GranularPermission.HRM_Leave_Submit,
            GranularPermission.HRM_Leave_Approve,
            GranularPermission.Finance_Budget_View,
            GranularPermission.Finance_CostCode_View,
            GranularPermission.Finance_Expense_View,
            GranularPermission.Finance_Expense_Submit,
            GranularPermission.Procurement_Vendor_View,
            GranularPermission.Finance_Invoice_View,
            GranularPermission.Finance_Payment_View,
            GranularPermission.Finance_PettyCash_View,
            GranularPermission.Procurement_MaterialRequest_View,
            GranularPermission.Procurement_MaterialRequest_Submit,
            GranularPermission.Procurement_PurchaseOrder_View,
            GranularPermission.Procurement_PurchaseOrder_Manage,
            GranularPermission.Procurement_Inventory_View,
            GranularPermission.Procurement_Inventory_Adjust,
            GranularPermission.Compliance_View,
            GranularPermission.Compliance_Manage,
            GranularPermission.Notifications_View,
            GranularPermission.Equipment_View,
            GranularPermission.Equipment_Manage);

        Grant(
            AppRoles.SiteManager,
            GranularPermission.Sites_View,
            GranularPermission.Sites_Manage,
            GranularPermission.Projects_View,
            GranularPermission.Projects_Manage,
            GranularPermission.Projects_DailyProgress_View,
            GranularPermission.Projects_DailyProgress_Create,
            GranularPermission.HRM_Employee_View,
            GranularPermission.HRM_SiteAssignment_View,
            GranularPermission.HRM_Attendance_View,
            GranularPermission.HRM_Attendance_Submit,
            GranularPermission.HRM_Leave_View,
            GranularPermission.HRM_Leave_Submit,
            GranularPermission.HRM_Leave_Approve,
            GranularPermission.Finance_Budget_View,
            GranularPermission.Finance_CostCode_View,
            GranularPermission.Finance_Expense_View,

            GranularPermission.Procurement_Vendor_View,
            GranularPermission.Procurement_Vendor_Manage,
            GranularPermission.Finance_Invoice_View,
            GranularPermission.Finance_Payment_View,
            GranularPermission.Finance_PettyCash_View,
            GranularPermission.Procurement_MaterialRequest_View,
            GranularPermission.Procurement_MaterialRequest_Submit,
            GranularPermission.Procurement_MaterialRequest_Approve,
            GranularPermission.Procurement_PurchaseOrder_View,
            GranularPermission.Procurement_PurchaseOrder_Manage,
            GranularPermission.Procurement_Inventory_View,
            GranularPermission.Procurement_Inventory_Adjust,
            GranularPermission.Compliance_View,
            GranularPermission.Compliance_Manage,
            GranularPermission.Notifications_View,
            GranularPermission.Equipment_View,
            GranularPermission.Equipment_Manage);

        Grant(
            AppRoles.SiteEngineer,
            GranularPermission.Sites_View,
            GranularPermission.Projects_View,
            GranularPermission.Projects_DailyProgress_View,
            GranularPermission.Projects_DailyProgress_Create,
            GranularPermission.Procurement_Inventory_View,
            GranularPermission.Compliance_View,
            GranularPermission.Notifications_View);

        Grant(
            AppRoles.Storekeeper,
            GranularPermission.Procurement_Vendor_View,
            GranularPermission.Procurement_MaterialRequest_View,
            GranularPermission.Procurement_MaterialRequest_Submit,
            GranularPermission.Procurement_PurchaseOrder_View,
            GranularPermission.Procurement_PurchaseOrder_Manage,
            GranularPermission.Procurement_Inventory_View,
            GranularPermission.Procurement_Inventory_Adjust,
            GranularPermission.Notifications_View);

        Grant(
            AppRoles.ProcurementOfficer,
            GranularPermission.Procurement_Vendor_View,
            GranularPermission.Procurement_Vendor_Manage,
            GranularPermission.Procurement_MaterialRequest_View,
            GranularPermission.Procurement_MaterialRequest_Submit,
            GranularPermission.Procurement_PurchaseOrder_View,
            GranularPermission.Procurement_PurchaseOrder_Manage,
            GranularPermission.Procurement_PurchaseOrder_Approve,
            GranularPermission.Procurement_Inventory_View,
            GranularPermission.Procurement_Inventory_Adjust,
            GranularPermission.Notifications_View,
            GranularPermission.Sites_View,
            GranularPermission.Projects_View,
            GranularPermission.Compliance_View,
            GranularPermission.Reports_View);

        Grant(
            AppRoles.FinanceOfficer,
            GranularPermission.Sites_View,
            GranularPermission.Projects_View,
            GranularPermission.Finance_Budget_View,
            GranularPermission.Finance_Budget_Manage,
            GranularPermission.Finance_Expense_View,
            GranularPermission.Finance_Expense_Approve,
            GranularPermission.Finance_Invoice_View,
            GranularPermission.Finance_Invoice_Manage,
            GranularPermission.Finance_Payment_View,
            GranularPermission.Finance_PettyCash_View,
            GranularPermission.Finance_PettyCash_Manage,
            GranularPermission.Finance_Payment_Manage,
            GranularPermission.Reports_View,
            GranularPermission.Reports_FinancialSummary_View,
            GranularPermission.Notifications_View);

        Grant(
            AppRoles.Accountant,
            GranularPermission.Sites_View,
            GranularPermission.Projects_View,
            GranularPermission.Equipment_View,
            GranularPermission.HRM_Payroll_View,
            GranularPermission.Finance_CostCode_View,
            GranularPermission.Finance_Budget_View,
            GranularPermission.Finance_Budget_Manage,
            GranularPermission.Finance_Expense_View,
            GranularPermission.Finance_Expense_Approve,
            GranularPermission.Finance_Invoice_View,
            GranularPermission.Finance_Invoice_Manage,
            GranularPermission.Finance_Payment_View,
            GranularPermission.Finance_PettyCash_View,
            GranularPermission.Finance_PettyCash_Manage,
            GranularPermission.Finance_Payment_Manage,
            GranularPermission.Procurement_PurchaseOrder_View,
            GranularPermission.Procurement_PurchaseOrder_Manage,
            GranularPermission.Procurement_PurchaseOrder_Approve,
            GranularPermission.Procurement_Inventory_View,
            GranularPermission.Procurement_Vendor_View,
            GranularPermission.Compliance_View,
            GranularPermission.Notifications_View,
            GranularPermission.Reports_View,
            GranularPermission.Reports_FinancialSummary_View);

        var hrOfficerPermissions = new[]
        {
            GranularPermission.HRM_Employee_View,
            GranularPermission.HRM_Employee_Manage,
            GranularPermission.HRM_Contractor_View,
            GranularPermission.HRM_Contractor_Manage,
            GranularPermission.HRM_Payroll_View,
            GranularPermission.HRM_Payroll_Approve,
            GranularPermission.HRM_Attendance_View,
            GranularPermission.HRM_Attendance_Submit,
            GranularPermission.HRM_Attendance_Override,
            GranularPermission.HRM_Attendance_Approve,
            GranularPermission.HRM_Shift_View,
            GranularPermission.HRM_Shift_Submit,
            GranularPermission.HRM_Leave_View,
            GranularPermission.HRM_Leave_Submit,
            GranularPermission.HRM_Leave_Approve,
            GranularPermission.HRM_SiteAssignment_View,
            GranularPermission.Sites_View,
            GranularPermission.HRM_SiteAssignment_Manage,
            GranularPermission.HRM_Timesheet_View,
            GranularPermission.HRM_Timesheet_Submit,
            GranularPermission.HRM_Timesheet_Approve,
            GranularPermission.Compliance_View,
            GranularPermission.Notifications_View,
            GranularPermission.Reports_View
        };

        Grant(AppRoles.HrOfficer, hrOfficerPermissions);
        Grant(AppRoles.HROfficer, hrOfficerPermissions);

        Grant(
            AppRoles.EquipmentManager,
            GranularPermission.Equipment_View,
            GranularPermission.Equipment_Manage,
            GranularPermission.Procurement_Inventory_View,
            GranularPermission.Notifications_View,
            GranularPermission.Sites_View);

        Grant(
            AppRoles.SafetyOfficer,
            GranularPermission.Sites_View,
            GranularPermission.Compliance_View,
            GranularPermission.Compliance_Manage,
            GranularPermission.Notifications_View,
            GranularPermission.Reports_View);

        Grant(
            AppRoles.Supervisor,
            GranularPermission.Sites_View,
            GranularPermission.Projects_View,
            GranularPermission.Projects_DailyProgress_View,
            GranularPermission.Projects_DailyProgress_Create,
            GranularPermission.HRM_Employee_View,
            GranularPermission.HRM_Payroll_View,
            GranularPermission.HRM_Attendance_View,
            GranularPermission.HRM_Attendance_Submit,
            GranularPermission.HRM_Leave_View,
            GranularPermission.HRM_Leave_Submit,
            GranularPermission.Procurement_Inventory_View,
            GranularPermission.Compliance_View,
            GranularPermission.Notifications_View);

        Grant(
            AppRoles.Employee,
            GranularPermission.HRM_Employee_View,
            GranularPermission.HRM_Payroll_View,
            GranularPermission.HRM_Attendance_View,
            GranularPermission.HRM_Attendance_Submit,
            GranularPermission.HRM_Leave_View,
            GranularPermission.HRM_Leave_Submit,
            GranularPermission.Notifications_View);

        if (roles.TryGetValue(AppRoles.SiteManager, out var siteManagerRole))
        {
            var expenseApprovalGrants = await dbContext.RoleGranularPermissions
                .Where(x =>
                    x.RoleId == siteManagerRole.Id &&
                    (x.Permission == GranularPermission.Finance_Expense_Submit ||
                     x.Permission == GranularPermission.Finance_Expense_Approve))
                .ToListAsync(cancellationToken);

            dbContext.RoleGranularPermissions.RemoveRange(expenseApprovalGrants);
        }

        if (roles.TryGetValue(
                AppRoles.ProcurementOfficer,
                out var procurementOfficerRole))
        {
            var excessivePermissions = await dbContext.RoleGranularPermissions
                .Where(x =>
                    x.RoleId == procurementOfficerRole.Id &&
                    (
                        x.Permission == GranularPermission.HRM_Payroll_View ||
                        x.Permission == GranularPermission.Finance_CostCode_View ||
                        x.Permission == GranularPermission.Finance_CostCode_Manage ||
                        x.Permission == GranularPermission.Finance_Budget_View ||
                        x.Permission == GranularPermission.Finance_Budget_Manage ||
                        x.Permission == GranularPermission.Finance_Expense_View ||
                        x.Permission == GranularPermission.Finance_Expense_Submit ||
                        x.Permission == GranularPermission.Finance_Expense_Approve ||
                        x.Permission == GranularPermission.Finance_Invoice_View ||
                        x.Permission == GranularPermission.Finance_Invoice_Manage ||
                        x.Permission == GranularPermission.Finance_Payment_View ||
                        x.Permission == GranularPermission.Finance_Payment_Manage ||
                        x.Permission == GranularPermission.Finance_PettyCash_View ||
                        x.Permission == GranularPermission.Finance_PettyCash_Manage ||
                        x.Permission == GranularPermission.Reports_FinancialSummary_View
                    ))
                .ToListAsync(cancellationToken);

            dbContext.RoleGranularPermissions.RemoveRange(excessivePermissions);
        }

        if (roles.TryGetValue(
                AppRoles.ProjectManager,
                out var projectManagerRole))
        {
            var expenseApprovalGrants = await dbContext.RoleGranularPermissions
                .Where(x =>
                    x.RoleId == projectManagerRole.Id &&
                    x.Permission == GranularPermission.Finance_Expense_Approve)
                .ToListAsync(cancellationToken);

            dbContext.RoleGranularPermissions.RemoveRange(expenseApprovalGrants);
        }

        var reportingPermissions = new[]
        {
            GranularPermission.Reports_View,
            GranularPermission.Reports_FinancialSummary_View,
            GranularPermission.Reports_Export
        };

        var reportingRoles = new[]
        {
            AppRoles.SuperAdmin,
            AppRoles.Administrator,
            AppRoles.CompanyAdmin,
            AppRoles.ProjectManager,
            AppRoles.SiteEngineer,
            AppRoles.Storekeeper,
            AppRoles.ProcurementOfficer,
            AppRoles.FinanceOfficer,
            AppRoles.HrOfficer,
            AppRoles.HROfficer,
            AppRoles.EquipmentManager,
            AppRoles.SafetyOfficer,
            AppRoles.Accountant
        };

        var staleReportingPermissions = await dbContext.RoleGranularPermissions
            .Include(x => x.Role)
            .Where(x =>
                reportingPermissions.Contains(x.Permission) &&
                !reportingRoles.Contains(x.Role.Name))
            .ToListAsync(cancellationToken);

        dbContext.RoleGranularPermissions.RemoveRange(staleReportingPermissions);

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}

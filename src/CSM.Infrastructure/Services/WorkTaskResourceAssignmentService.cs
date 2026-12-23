using CSM.Application.Common.Exceptions;
using CSM.Application.Projects.WorkTaskResourceAssignments;
using CSM.Application.Projects.WorkTaskResourceAssignments.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.HRM;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Projects;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class WorkTaskResourceAssignmentService : IWorkTaskResourceAssignmentService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public WorkTaskResourceAssignmentService(
        ApplicationDbContext dbContext,
        IPermissionEvaluator permissionEvaluator)
    {
        _dbContext = dbContext;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyList<WorkTaskResourceAssignmentResponse>> GetByTaskAsync(
        Guid workTaskId,
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsurePermissionAsync(currentUserId, GranularPermission.Projects_View, cancellationToken);

        var task = await GetWorkTaskAsync(workTaskId, actor, cancellationToken);
        await EnsureProjectAccessAsync(actor, task.Project, cancellationToken);

        var query = _dbContext.WorkTaskResourceAssignments
            .AsNoTracking()
            .Include(x => x.Employee)
            .Where(x => x.WorkTaskId == workTaskId && !x.IsDeleted);

        if (IsSuperAdmin(actor))
            query = query.IgnoreQueryFilters();
        else
            query = query.Where(x => x.CompanyId == GetActorCompanyId(actor));

        return await query
            .OrderBy(x => x.AssignedDate)
            .Select(x => new WorkTaskResourceAssignmentResponse
            {
                Id = x.Id,
                WorkTaskId = x.WorkTaskId,
                EmployeeId = x.EmployeeId,
                EmployeeName = x.Employee.FirstName + " " + x.Employee.LastName,
                Role = x.Role,
                PlannedHours = x.PlannedHours,
                ActualHours = x.ActualHours,
                AssignedDate = x.AssignedDate,
                Remarks = x.Remarks
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<WorkTaskResourceAssignmentResponse> CreateAsync(
        CreateWorkTaskResourceAssignmentRequest request,
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsurePermissionAsync(currentUserId, GranularPermission.Projects_Manage, cancellationToken);
        EnsureCanModify(actor);

        var task = await GetWorkTaskAsync(request.WorkTaskId, actor, cancellationToken);
        await EnsureProjectAccessAsync(actor, task.Project, cancellationToken);

        if (!await ProjectDataAccess.IsOperationalSiteAsync(
                _dbContext, task.Project.ConstructionSiteId, cancellationToken))
        {
            throw new WorkTaskManagementException(
                "Cannot create work task resource assignments for an inactive, completed, or closed construction site.",
                ManagementErrorType.Conflict);
        }

        EnsureProjectCanBeModified(task.Project);

        var employee = await GetEmployeeAsync(request.EmployeeId, actor, cancellationToken);

        await ValidateAssignmentAsync(
            employee, task, request.Role, request.PlannedHours,
            request.ActualHours, request.AssignedDate, null, cancellationToken);

        var entity = new WorkTaskResourceAssignment
        {
            CompanyId = task.CompanyId,
            WorkTaskId = task.Id,
            EmployeeId = employee.Id,
            Role = request.Role.Trim(),
            PlannedHours = request.PlannedHours,
            ActualHours = request.ActualHours,
            AssignedDate = request.AssignedDate,
            Remarks = Clean(request.Remarks)
        };

        _dbContext.WorkTaskResourceAssignments.Add(entity);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return Map(entity, employee);
    }

    public async Task<WorkTaskResourceAssignmentResponse> UpdateAsync(
        Guid id,
        UpdateWorkTaskResourceAssignmentRequest request,
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsurePermissionAsync(currentUserId, GranularPermission.Projects_Manage, cancellationToken);
        EnsureCanModify(actor);

        var query = _dbContext.WorkTaskResourceAssignments
            .Include(x => x.Employee)
            .ThenInclude(x => x.SiteAssignments)
            .Include(x => x.WorkTask)
            .ThenInclude(x => x.Project)
            .AsQueryable();

        if (IsSuperAdmin(actor))
            query = query.IgnoreQueryFilters();
        else
            query = query.Where(x => x.CompanyId == GetActorCompanyId(actor));

        var entity = await query.SingleOrDefaultAsync(
            x => x.Id == id && !x.IsDeleted, cancellationToken)
            ?? throw NotFound("Work task resource assignment was not found.");

        await EnsureProjectAccessAsync(actor, entity.WorkTask.Project, cancellationToken);
        EnsureProjectCanBeModified(entity.WorkTask.Project);

        await ValidateAssignmentAsync(
            entity.Employee, entity.WorkTask, request.Role,
            request.PlannedHours, request.ActualHours, request.AssignedDate,
            entity.Id, cancellationToken);

        entity.Role = request.Role.Trim();
        entity.PlannedHours = request.PlannedHours;
        entity.ActualHours = request.ActualHours;
        entity.AssignedDate = request.AssignedDate;
        entity.Remarks = Clean(request.Remarks);

        await _dbContext.SaveChangesAsync(cancellationToken);
        return Map(entity, entity.Employee);
    }

    public async Task DeleteAsync(
        Guid id,
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);
        await EnsurePermissionAsync(currentUserId, GranularPermission.Projects_Manage, cancellationToken);
        EnsureCanModify(actor);

        var query = _dbContext.WorkTaskResourceAssignments
            .Include(x => x.WorkTask)
            .ThenInclude(x => x.Project)
            .AsQueryable();

        if (IsSuperAdmin(actor))
            query = query.IgnoreQueryFilters();
        else
            query = query.Where(x => x.CompanyId == GetActorCompanyId(actor));

        var entity = await query.SingleOrDefaultAsync(
            x => x.Id == id && !x.IsDeleted, cancellationToken)
            ?? throw NotFound("Work task resource assignment was not found.");

        await EnsureProjectAccessAsync(actor, entity.WorkTask.Project, cancellationToken);
        EnsureProjectCanBeModified(entity.WorkTask.Project);

        _dbContext.WorkTaskResourceAssignments.Remove(entity);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<WorkTask> GetWorkTaskAsync(
        Guid workTaskId,
        User actor,
        CancellationToken cancellationToken)
    {
        var query = _dbContext.WorkTasks.AsQueryable();

        if (IsSuperAdmin(actor))
            query = query.IgnoreQueryFilters();
        else
            query = query.Where(x => x.CompanyId == GetActorCompanyId(actor));

        return await query
            .Include(x => x.Project)
            .SingleOrDefaultAsync(x => x.Id == workTaskId && !x.IsDeleted, cancellationToken)
            ?? throw NotFound("Work task was not found.");
    }

    private async Task<Employee> GetEmployeeAsync(
        Guid employeeId,
        User actor,
        CancellationToken cancellationToken)
    {
        var query = _dbContext.Employees
            .Include(x => x.SiteAssignments)
            .AsQueryable();

        if (IsSuperAdmin(actor))
            query = query.IgnoreQueryFilters();
        else
            query = query.Where(x => x.CompanyId == GetActorCompanyId(actor));

        return await query.SingleOrDefaultAsync(
            x => x.Id == employeeId && !x.IsDeleted, cancellationToken)
            ?? throw NotFound("Employee was not found.");
    }

    private async Task ValidateAssignmentAsync(
        Employee employee,
        WorkTask task,
        string role,
        decimal plannedHours,
        decimal actualHours,
        DateOnly assignedDate,
        Guid? excludedAssignmentId,
        CancellationToken cancellationToken)
    {
        if (employee.CompanyId != task.CompanyId)
            throw Validation("The employee and work task must belong to the same company.");

        if (employee.Status != EmployeeStatus.Active)
            throw Validation("Only active employees can be assigned to a work task.");

        if (string.IsNullOrWhiteSpace(role) || role.Trim().Length > 100)
            throw Validation("Assignment role is required and must not exceed 100 characters.");

        if (plannedHours < 0m || plannedHours > 9999m ||
            actualHours < 0m || actualHours > 9999m)
            throw Validation("Planned and actual hours must be between 0 and 9,999.");

        if (assignedDate == default)
            throw Validation("Assignment date is required.");

        if (employee.EmployeeScope == EmployeeScope.Site &&
            (task.Project.ConstructionSiteId == Guid.Empty ||
             !employee.SiteAssignments.Any(a =>
                 !a.IsDeleted &&
                 a.ConstructionSiteId == task.Project.ConstructionSiteId &&
                 a.StartDate <= assignedDate &&
                 (!a.EndDate.HasValue || a.EndDate.Value >= assignedDate))))
            throw Validation("The employee must have an active site assignment covering the resource assignment date.");

        var duplicateQuery = _dbContext.WorkTaskResourceAssignments
            .IgnoreQueryFilters()
            .Where(x =>
                !x.IsDeleted &&
                x.CompanyId == task.CompanyId &&
                x.WorkTaskId == task.Id &&
                x.EmployeeId == employee.Id &&
                x.AssignedDate == assignedDate);

        if (excludedAssignmentId.HasValue)
            duplicateQuery = duplicateQuery.Where(x => x.Id != excludedAssignmentId.Value);

        if (await duplicateQuery.AnyAsync(cancellationToken))
            throw new WorkTaskManagementException(
                "This employee is already assigned to the same work task on that date.",
                ManagementErrorType.Conflict);
    }

    private async Task<User> GetActorAsync(Guid userId, CancellationToken cancellationToken)
    {
        return await _dbContext.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(r => !r.IsDeleted && !r.Role.IsDeleted))
            .ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(
                x => x.Id == userId && x.IsActive && !x.IsDeleted,
                cancellationToken)
            ?? throw NotFound("Current user was not found or is inactive.");
    }

    private async Task EnsurePermissionAsync(
        Guid userId,
        GranularPermission permission,
        CancellationToken cancellationToken)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                userId, permission.ToString(), cancellationToken))
            throw new WorkTaskManagementException(
                "You do not have permission to perform this resource assignment operation.",
                ManagementErrorType.Forbidden);
    }

    private async Task EnsureProjectAccessAsync(
        User actor,
        Project project,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor))
            return;

        EnsureProjectRole(actor);

        if (actor.CompanyId != project.CompanyId)
            throw new WorkTaskManagementException(
                "You cannot access a project outside your company.",
                ManagementErrorType.Forbidden);

        if (!await UserSiteScope.HasAccessToSiteAsync(
                _dbContext, actor, project.CompanyId,
                project.ConstructionSiteId, cancellationToken))
            throw new WorkTaskManagementException(
                "You are not assigned to this project's site.",
                ManagementErrorType.Forbidden);
    }

    private static void EnsureProjectRole(User actor)
    {
        if (HasRole(actor, AppRoles.CompanyAdmin) ||
            HasRole(actor, AppRoles.SiteManager) ||
            HasRole(actor, AppRoles.Supervisor))
            return;

        throw new WorkTaskManagementException(
            "You are not authorized to access work tasks.",
            ManagementErrorType.Forbidden);
    }

    private static void EnsureCanModify(User actor)
    {
        if (IsSuperAdmin(actor) ||
            HasRole(actor, AppRoles.CompanyAdmin) ||
            HasRole(actor, AppRoles.SiteManager))
            return;

        throw new WorkTaskManagementException(
            "You are not authorized to create or modify work task assignments.",
            ManagementErrorType.Forbidden);
    }

    private static void EnsureProjectCanBeModified(Project project)
    {
        if (project.Status is ProjectStatus.Completed or
            ProjectStatus.Cancelled or ProjectStatus.Closed)
            throw new WorkTaskManagementException(
                $"Work task assignments cannot be modified while the project is {project.Status}.");
    }

    private static bool IsSuperAdmin(User user) => HasRole(user, AppRoles.SuperAdmin);

    private static bool HasRole(User user, string roleName) =>
        user.UserRoles.Any(x =>
            !x.IsDeleted &&
            !x.Role.IsDeleted &&
            string.Equals(x.Role.Name, roleName, StringComparison.OrdinalIgnoreCase));

    private static Guid GetActorCompanyId(User actor) =>
        actor.CompanyId ?? throw new WorkTaskManagementException(
            "Current user is not assigned to a company.",
            ManagementErrorType.Forbidden);

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static WorkTaskResourceAssignmentResponse Map(
        WorkTaskResourceAssignment entity,
        Employee employee) =>
        new()
        {
            Id = entity.Id,
            WorkTaskId = entity.WorkTaskId,
            EmployeeId = entity.EmployeeId,
            EmployeeName = employee.FirstName + " " + employee.LastName,
            Role = entity.Role,
            PlannedHours = entity.PlannedHours,
            ActualHours = entity.ActualHours,
            AssignedDate = entity.AssignedDate,
            Remarks = entity.Remarks
        };

    private static WorkTaskManagementException NotFound(string message) =>
        new(message, ManagementErrorType.NotFound);

    private static WorkTaskManagementException Validation(string message) =>
        new(message, ManagementErrorType.Validation);
}

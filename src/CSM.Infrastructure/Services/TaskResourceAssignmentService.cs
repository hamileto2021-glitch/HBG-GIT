using CSM.Application.Common.Exceptions;
using CSM.Application.Projects.ResourceAssignments;
using CSM.Application.Projects.ResourceAssignments.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Projects;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class TaskResourceAssignmentService : ITaskResourceAssignmentService
{
    private readonly ApplicationDbContext _context;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public TaskResourceAssignmentService(
        ApplicationDbContext context,
        IPermissionEvaluator permissionEvaluator)
    {
        _context = context;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyList<TaskResourceAssignmentResponse>> GetByTaskAsync(
        Guid wbsTaskId,
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_View,
            cancellationToken);

        var taskQuery = _context.WbsTasks.AsQueryable();

        if (IsSuperAdmin(actor))
        {
            taskQuery = taskQuery.IgnoreQueryFilters();
        }

        var task = await taskQuery
            .Include(x => x.Project)
            .SingleOrDefaultAsync(
                x => x.Id == wbsTaskId && !x.IsDeleted,
                cancellationToken)
            ?? throw new InvalidOperationException("WBS task not found.");

        await EnsureProjectAccessAsync(actor, task.Project, cancellationToken);

        var query = _context.TaskResourceAssignments
            .AsNoTracking()
            .Include(x => x.Employee)
            .Where(x => x.WbsTaskId == wbsTaskId && !x.IsDeleted);

        if (IsSuperAdmin(actor))
        {
            query = query.IgnoreQueryFilters();
        }
        else
        {
            query = query.Where(x => x.CompanyId == GetActorCompanyId(actor));
        }

        return await query
            .Select(x => new TaskResourceAssignmentResponse
            {
                Id = x.Id,
                WbsTaskId = x.WbsTaskId,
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

    public async Task<TaskResourceAssignmentResponse> CreateAsync(
        CreateTaskResourceAssignmentRequest request,
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_Manage,
            cancellationToken);

        var taskQuery = _context.WbsTasks.AsQueryable();

        if (IsSuperAdmin(actor))
        {
            taskQuery = taskQuery.IgnoreQueryFilters();
        }

        var task = await taskQuery
            .Include(x => x.Project)
            .SingleOrDefaultAsync(
                x => x.Id == request.WbsTaskId && !x.IsDeleted,
                cancellationToken)
            ?? throw new InvalidOperationException("WBS task not found.");

        await EnsureProjectAccessAsync(actor, task.Project, cancellationToken);

        if (!await ProjectDataAccess.IsOperationalSiteAsync(
                _context, task.Project.ConstructionSiteId, cancellationToken))
        {
            throw new InvalidOperationException(
                "Cannot create task resource assignments for an inactive, completed, or closed construction site.");
        }

        var employeeQuery = _context.Employees
            .Include(x => x.SiteAssignments)
            .AsQueryable();

        if (IsSuperAdmin(actor))
        {
            employeeQuery = employeeQuery.IgnoreQueryFilters();
        }

        var employee = await employeeQuery
            .SingleOrDefaultAsync(
                x => x.Id == request.EmployeeId && !x.IsDeleted,
                cancellationToken)
            ?? throw new InvalidOperationException("Employee not found.");

        await ValidateAssignmentAsync(
            employee,
            task,
            request.Role,
            request.PlannedHours,
            request.ActualHours,
            request.AssignedDate,
            null,
            cancellationToken);

        var entity = new TaskResourceAssignment
        {
            CompanyId = task.CompanyId,
            WbsTaskId = request.WbsTaskId,
            EmployeeId = request.EmployeeId,
            Role = request.Role.Trim(),
            PlannedHours = request.PlannedHours,
            ActualHours = request.ActualHours,
            AssignedDate = request.AssignedDate,
            Remarks = request.Remarks
        };

        _context.TaskResourceAssignments.Add(entity);
        await _context.SaveChangesAsync(cancellationToken);

        return new TaskResourceAssignmentResponse
        {
            Id = entity.Id,
            WbsTaskId = entity.WbsTaskId,
            EmployeeId = entity.EmployeeId,
            EmployeeName = employee.FirstName + " " + employee.LastName,
            Role = entity.Role,
            PlannedHours = entity.PlannedHours,
            ActualHours = entity.ActualHours,
            AssignedDate = entity.AssignedDate,
            Remarks = entity.Remarks
        };
    }

    public async Task<TaskResourceAssignmentResponse> UpdateAsync(
        Guid id,
        UpdateTaskResourceAssignmentRequest request,
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_Manage,
            cancellationToken);

        var query = _context.TaskResourceAssignments
            .Include(x => x.Employee)
            .ThenInclude(x => x.SiteAssignments)
            .Include(x => x.WbsTask)
            .ThenInclude(x => x.Project)
            .AsQueryable();

        if (IsSuperAdmin(actor))
        {
            query = query.IgnoreQueryFilters();
        }
        else
        {
            query = query.Where(x => x.CompanyId == GetActorCompanyId(actor));
        }

        var entity = await query
            .SingleOrDefaultAsync(
                x => x.Id == id && !x.IsDeleted,
                cancellationToken)
            ?? throw new InvalidOperationException("Assignment not found.");

        await EnsureProjectAccessAsync(
            actor,
            entity.WbsTask.Project,
            cancellationToken);

        await ValidateAssignmentAsync(
            entity.Employee,
            entity.WbsTask,
            request.Role,
            request.PlannedHours,
            request.ActualHours,
            request.AssignedDate,
            entity.Id,
            cancellationToken);

        entity.Role = request.Role.Trim();
        entity.PlannedHours = request.PlannedHours;
        entity.ActualHours = request.ActualHours;
        entity.AssignedDate = request.AssignedDate;
        entity.Remarks = request.Remarks;

        await _context.SaveChangesAsync(cancellationToken);

        return new TaskResourceAssignmentResponse
        {
            Id = entity.Id,
            WbsTaskId = entity.WbsTaskId,
            EmployeeId = entity.EmployeeId,
            EmployeeName = entity.Employee.FirstName + " " + entity.Employee.LastName,
            Role = entity.Role,
            PlannedHours = entity.PlannedHours,
            ActualHours = entity.ActualHours,
            AssignedDate = entity.AssignedDate,
            Remarks = entity.Remarks
        };
    }

    public async Task DeleteAsync(
        Guid id,
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_Manage,
            cancellationToken);

        var query = _context.TaskResourceAssignments
            .Include(x => x.WbsTask)
            .ThenInclude(x => x.Project)
            .AsQueryable();

        if (IsSuperAdmin(actor))
        {
            query = query.IgnoreQueryFilters();
        }
        else
        {
            query = query.Where(x => x.CompanyId == GetActorCompanyId(actor));
        }

        var entity = await query
            .SingleOrDefaultAsync(
                x => x.Id == id && !x.IsDeleted,
                cancellationToken)
            ?? throw new InvalidOperationException("Assignment not found.");

        await EnsureProjectAccessAsync(
            actor,
            entity.WbsTask.Project,
            cancellationToken);

        _context.TaskResourceAssignments.Remove(entity);
        await _context.SaveChangesAsync(cancellationToken);
    }

    private async Task ValidateAssignmentAsync(
        CSM.Domain.Entities.HRM.Employee employee,
        WbsTask task,
        string role,
        decimal plannedHours,
        decimal actualHours,
        DateOnly assignedDate,
        Guid? excludedAssignmentId,
        CancellationToken cancellationToken)
    {
        if (employee.CompanyId != task.CompanyId)
        {
            throw new InvalidOperationException(
                "The employee and WBS task must belong to the same company.");
        }

        if (employee.Status != CSM.Domain.Enums.EmployeeStatus.Active)
        {
            throw new InvalidOperationException(
                "Only active employees can be assigned to a WBS task.");
        }

        if (string.IsNullOrWhiteSpace(role) || role.Trim().Length > 100)
        {
            throw new InvalidOperationException(
                "Assignment role is required and must not exceed 100 characters.");
        }

        if (plannedHours < 0m || plannedHours > 9999m ||
            actualHours < 0m || actualHours > 9999m)
        {
            throw new InvalidOperationException(
                "Planned and actual hours must be between 0 and 9,999.");
        }

        if (assignedDate == default)
        {
            throw new InvalidOperationException(
                "Assignment date is required.");
        }

        if (employee.EmployeeScope == CSM.Domain.Enums.EmployeeScope.Site &&
            !employee.SiteAssignments.Any(assignment =>
                !assignment.IsDeleted &&
                assignment.ConstructionSiteId == task.Project.ConstructionSiteId &&
                assignment.StartDate <= assignedDate &&
                (!assignment.EndDate.HasValue ||
                 assignment.EndDate.Value >= assignedDate)))
        {
            throw new InvalidOperationException(
                "The employee must have an active site assignment covering the resource assignment date.");
        }

        var duplicateQuery = _context.TaskResourceAssignments
            .IgnoreQueryFilters()
            .Where(x =>
                !x.IsDeleted &&
                x.CompanyId == task.CompanyId &&
                x.WbsTaskId == task.Id &&
                x.EmployeeId == employee.Id &&
                x.AssignedDate == assignedDate);

        if (excludedAssignmentId.HasValue)
        {
            duplicateQuery = duplicateQuery.Where(
                x => x.Id != excludedAssignmentId.Value);
        }

        if (await duplicateQuery.AnyAsync(cancellationToken))
        {
            throw new InvalidOperationException(
                "This employee is already assigned to the same WBS task on that date.");
        }
    }

    private async Task<User> GetActorAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return await _context.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted))
            .ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(
                x => x.Id == userId &&
                     x.IsActive &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new InvalidOperationException(
                "Current user was not found or is inactive.");
    }

    private async Task EnsurePermissionAsync(
        Guid currentUserId,
        GranularPermission permission,
        CancellationToken cancellationToken)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
            currentUserId,
            permission.ToString(),
            cancellationToken))
        {
            throw new ProjectManagementException(
                "You do not have permission to perform this resource assignment operation.",
                ManagementErrorType.Forbidden);
        }
    }

    private async Task EnsureProjectAccessAsync(
        User actor,
        Project project,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor))
        {
            return;
        }

        if (actor.CompanyId != project.CompanyId)
        {
            throw new InvalidOperationException(
                "You cannot access a project outside your company.");
        }

        if (!await UserSiteScope.HasAccessToSiteAsync(
            _context,
            actor,
            project.CompanyId,
            project.ConstructionSiteId,
            cancellationToken))
        {
            throw new InvalidOperationException(
                "You are not assigned to this project's site.");
        }
    }

    private static Guid GetActorCompanyId(User actor)
    {
        return actor.CompanyId
            ?? throw new InvalidOperationException(
                "Current user is not assigned to a company.");
    }

    private static bool IsSuperAdmin(User actor) =>
        actor.UserRoles.Any(x =>
            !x.IsDeleted &&
            !x.Role.IsDeleted &&
            string.Equals(
                x.Role.Name,
                AppRoles.SuperAdmin,
                StringComparison.OrdinalIgnoreCase));
}

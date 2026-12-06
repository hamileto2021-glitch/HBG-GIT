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

        if (employee.CompanyId != task.CompanyId)
        {
            throw new InvalidOperationException(
                "The employee and WBS task must belong to the same company.");
        }

        if (employee.EmployeeScope == CSM.Domain.Enums.EmployeeScope.Site &&
            !employee.SiteAssignments.Any(assignment =>
                !assignment.IsDeleted &&
                assignment.EndDate == null &&
                assignment.ConstructionSiteId == task.Project.ConstructionSiteId))
        {
            throw new InvalidOperationException(
                "The employee is not assigned to the WBS task's construction site.");
        }

        var entity = new TaskResourceAssignment
        {
            CompanyId = task.CompanyId,
            WbsTaskId = request.WbsTaskId,
            EmployeeId = request.EmployeeId,
            Role = request.Role,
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

        entity.Role = request.Role;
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

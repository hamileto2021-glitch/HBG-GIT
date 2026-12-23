using CSM.Domain.Enums;
using CSM.Application.Common.Security;
using System.Linq.Expressions;
using CSM.Application.Common.Exceptions;
using CSM.Application.Projects.WbsTasks;
using CSM.Application.Projects.WbsTasks.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Projects;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class WbsTaskService : IWbsTaskService
{
    private readonly ApplicationDbContext _context;
    private readonly IPermissionEvaluator _permissionEvaluator;

    public WbsTaskService(
        ApplicationDbContext context,
        IPermissionEvaluator permissionEvaluator)
    {
        _context = context;
        _permissionEvaluator = permissionEvaluator;
    }

    public async Task<IReadOnlyCollection<WbsTaskResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_View,
            "You do not have permission to view WBS tasks.",
            cancellationToken);

        var scope = await ProjectDataAccess.GetScopeAsync(
            _context,
            currentUserId,
            cancellationToken);

        return await _context.WbsTasks
            .AsNoTracking()
            .Where(x =>
                (scope.IsSuperAdmin || x.CompanyId == scope.CompanyId) &&
                (scope.CanAccessAllSites ||
                 scope.AccessibleSiteIds.Contains(
                     x.Project.ConstructionSiteId)))
            .OrderBy(x => x.TaskCode)
            .Select(MapToResponse)
            .ToListAsync(cancellationToken);
    }

    public async Task<WbsTaskResponse?> GetByIdAsync(
        Guid currentUserId,
        Guid taskId,
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_View,
            "You do not have permission to view WBS tasks.",
            cancellationToken);

        var scope = await ProjectDataAccess.GetScopeAsync(
            _context,
            currentUserId,
            cancellationToken);

        return await _context.WbsTasks
            .AsNoTracking()
            .Where(x =>
                x.Id == taskId &&
                (scope.IsSuperAdmin || x.CompanyId == scope.CompanyId) &&
                (scope.CanAccessAllSites ||
                 scope.AccessibleSiteIds.Contains(
                     x.Project.ConstructionSiteId)))
            .Select(MapToResponse)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<WbsTaskResponse> CreateAsync(
        Guid currentUserId,
        CreateWbsTaskRequest request,
        CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(
            currentUserId,
            GranularPermission.Projects_Manage,
            "You do not have permission to create WBS tasks.",
            cancellationToken);

        var scope = await ProjectDataAccess.GetScopeAsync(
            _context,
            currentUserId,
            cancellationToken);
        var projectAccess = await ProjectDataAccess.GetProjectAccessAsync(
            _context,
            scope,
            request.ProjectId,
            cancellationToken,
            requireOperationalSite: true);

        if (request.MilestoneId != Guid.Empty &&
            !await _context.Milestones.AnyAsync(
                milestone =>
                    milestone.Id == request.MilestoneId &&
                    milestone.ProjectId == request.ProjectId &&
                    milestone.CompanyId == projectAccess.CompanyId,
                cancellationToken))
        {
            throw new UnauthorizedAccessException(
                "The milestone is not available in this project.");
        }

        if (request.AssignedEmployeeId.HasValue &&
            !await _context.Employees.AnyAsync(
                employee =>
                    employee.Id == request.AssignedEmployeeId.Value &&
                    employee.CompanyId == projectAccess.CompanyId,
                cancellationToken))
        {
            throw new UnauthorizedAccessException(
                "The employee is not available in this company.");
        }

        var task = new WbsTask
        {
            CompanyId = projectAccess.CompanyId,

            ProjectId = request.ProjectId,
            MilestoneId = request.MilestoneId == Guid.Empty
                ? null
                : request.MilestoneId,
            AssignedEmployeeId = request.AssignedEmployeeId,

            TaskCode = request.TaskCode,
            Name = request.Name,
            Description = request.Description,

            PlannedStartDate = request.PlannedStartDate,
            PlannedFinishDate = request.PlannedFinishDate,
            ActualStartDate = request.ActualStartDate,
            ActualFinishDate = request.ActualFinishDate,

            Status = request.Status,
            Priority = request.Priority,

            ProgressPercentage = request.ProgressPercentage,
            EstimatedHours = request.EstimatedHours,
            ActualHours = request.ActualHours
        };

        _context.WbsTasks.Add(task);
        await _context.SaveChangesAsync(cancellationToken);

        return MapToResponse.Compile()(task);
    }


    private async Task EnsurePermissionAsync(
        Guid currentUserId,
        GranularPermission permission,
        string message,
        CancellationToken cancellationToken)
    {
        if (!await _permissionEvaluator.HasPermissionAsync(
                currentUserId,
                permission.ToString(),
                cancellationToken))
        {
            throw new WbsTaskManagementException(
                message,
                ManagementErrorType.Forbidden);
        }
    }

    private static readonly Expression<Func<WbsTask, WbsTaskResponse>>
        MapToResponse = task => new WbsTaskResponse
        {
            Id = task.Id,
            CompanyId = task.CompanyId,

            ProjectId = task.ProjectId,
            MilestoneId = task.MilestoneId,
            AssignedEmployeeId = task.AssignedEmployeeId,

            TaskCode = task.TaskCode,
            Name = task.Name,
            Description = task.Description,

            PlannedStartDate = task.PlannedStartDate,
            PlannedFinishDate = task.PlannedFinishDate,
            ActualStartDate = task.ActualStartDate,
            ActualFinishDate = task.ActualFinishDate,

            Status = task.Status,
            Priority = task.Priority,

            ProgressPercentage = task.ProgressPercentage,
            EstimatedHours = task.EstimatedHours,
            ActualHours = task.ActualHours
        };
}
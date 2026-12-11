using System.Security.Claims;
using CSM.Application.Common.Exceptions;
using CSM.Application.Projects.WorkTaskResourceAssignments;
using CSM.Application.Projects.WorkTaskResourceAssignments.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/work-task-resource-assignments")]
[Authorize]
public sealed class WorkTaskResourceAssignmentsController : ControllerBase
{
    private readonly IWorkTaskResourceAssignmentService _service;

    public WorkTaskResourceAssignmentsController(
        IWorkTaskResourceAssignmentService service)
    {
        _service = service;
    }

    [HttpGet("task/{workTaskId:guid}")]
    [Authorize(Policy = "Projects.View")]
    public async Task<ActionResult<IReadOnlyList<WorkTaskResourceAssignmentResponse>>> GetByTask(
        Guid workTaskId,
        CancellationToken cancellationToken)
    {
        try
        {
            var assignments = await _service.GetByTaskAsync(
                workTaskId, GetCurrentUserId(), cancellationToken);
            return Ok(assignments);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPost]
    [Authorize(Policy = "Projects.Manage")]
    public async Task<ActionResult<WorkTaskResourceAssignmentResponse>> Create(
        CreateWorkTaskResourceAssignmentRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var assignment = await _service.CreateAsync(
                request, GetCurrentUserId(), cancellationToken);

            return CreatedAtAction(
                nameof(GetByTask),
                new { workTaskId = assignment.WorkTaskId },
                assignment);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "Projects.Manage")]
    public async Task<ActionResult<WorkTaskResourceAssignmentResponse>> Update(
        Guid id,
        UpdateWorkTaskResourceAssignmentRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var assignment = await _service.UpdateAsync(
                id, request, GetCurrentUserId(), cancellationToken);
            return Ok(assignment);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = "Projects.Manage")]
    public async Task<IActionResult> Delete(
        Guid id,
        CancellationToken cancellationToken)
    {
        try
        {
            await _service.DeleteAsync(id, GetCurrentUserId(), cancellationToken);
            return NoContent();
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    private Guid GetCurrentUserId()
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(value, out var userId))
            throw new WorkTaskManagementException(
                "Authenticated user identifier is invalid.");

        return userId;
    }
}

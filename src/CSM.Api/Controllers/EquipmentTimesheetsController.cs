using System.Security.Claims;
using CSM.Application.Common.Exceptions;
using CSM.Application.Procurement.EquipmentTimesheets;
using CSM.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[ApiController]
[Authorize(Policy = "Equipment.View")]
[Route("api/[controller]")]
public sealed class EquipmentTimesheetsController : ControllerBase
{
    private readonly EquipmentTimesheetService _service;

    public EquipmentTimesheetsController(
        EquipmentTimesheetService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<EquipmentTimesheetResponse>>> GetAll(
        [FromQuery] Guid? equipmentId,
        CancellationToken cancellationToken)
    {
        var result = await _service.GetAllAsync(
            GetCurrentUserId(),
            equipmentId,
            cancellationToken);

        return Ok(result);
    }

    [HttpPost]
    [Authorize(Policy = "Equipment.Manage")]
    public async Task<ActionResult<EquipmentTimesheetResponse>> Create(
        CreateEquipmentTimesheetRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _service.CreateAsync(
            GetCurrentUserId(),
            request,
            cancellationToken);

        return Ok(result);
    }

    private Guid GetCurrentUserId()
    {
        var value =
            User.FindFirstValue(ClaimTypes.NameIdentifier) ??
            User.FindFirstValue("sub");

        if (!Guid.TryParse(value, out var userId))
        {
            throw new EquipmentManagementException(
                "Current user identity is invalid.");
        }

        return userId;
    }
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<EquipmentTimesheetResponse>> GetById(
        Guid id,
        CancellationToken cancellationToken)
    {
        var result = await _service.GetByIdAsync(
            GetCurrentUserId(),
            id,
            cancellationToken);

        return Ok(result);
    }
    [HttpPut("{id:guid}")]
    [Authorize(Policy = "Equipment.Manage")]
    public async Task<ActionResult<EquipmentTimesheetResponse>> Update(
        Guid id,
        CreateEquipmentTimesheetRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _service.UpdateAsync(
            GetCurrentUserId(),
            id,
            request,
            cancellationToken);

        return Ok(result);
    }
}
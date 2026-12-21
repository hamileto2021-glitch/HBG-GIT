using CSM.Application.Common.Exceptions;
using CSM.Application.Procurement.EquipmentHourLogs;
using CSM.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = "Equipment.View")]
public class EquipmentHourLogsController : ControllerBase
{
    private readonly EquipmentHourLogService _service;

    public EquipmentHourLogsController(EquipmentHourLogService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<EquipmentHourLogResponse>>> GetAll(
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
    public async Task<ActionResult<EquipmentHourLogResponse>> Create(
        CreateEquipmentHourLogRequest request,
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
}
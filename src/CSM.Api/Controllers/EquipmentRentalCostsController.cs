using System.Security.Claims;
using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Security;
using CSM.Application.Procurement.EquipmentRentalCosts;
using CSM.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = "Equipment.View")]
public sealed class EquipmentRentalCostsController : ControllerBase
{
    private readonly EquipmentRentalCostService _service;

    public EquipmentRentalCostsController(
        EquipmentRentalCostService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<EquipmentRentalCostResponse>>> GetAll(
        [FromQuery] Guid? equipmentId,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _service.GetAllAsync(
                GetCurrentUserId(), equipmentId, cancellationToken);

            return Ok(result);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<EquipmentRentalCostResponse>> GetById(
        Guid id,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _service.GetByIdAsync(
                GetCurrentUserId(), id, cancellationToken);

            return Ok(result);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [Authorize(Policy = "Equipment.Manage")]
    [HttpPost]
    public async Task<ActionResult<EquipmentRentalCostResponse>> Create(
        [FromBody] CreateEquipmentRentalCostRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _service.CreateAsync(
                GetCurrentUserId(), request, cancellationToken);

            return CreatedAtAction(
                nameof(GetById),
                new { id = result.Id },
                result);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [Authorize(Policy = "Equipment.Manage")]
    [HttpPut("{id:guid}")]
    public async Task<ActionResult<EquipmentRentalCostResponse>> Update(
        Guid id,
        [FromBody] UpdateEquipmentRentalCostRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _service.UpdateAsync(
                GetCurrentUserId(), id, request, cancellationToken);

            return Ok(result);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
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

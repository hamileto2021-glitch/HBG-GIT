using System.Security.Claims;
using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Security;
using CSM.Application.Payroll;
using CSM.Application.Payroll.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class SalaryStructuresController : ControllerBase
{
    private readonly ISalaryStructureService _service;

    public SalaryStructuresController(
        ISalaryStructureService service)
    {
        _service = service;
    }

    [HttpGet("{employeeId:guid}")]
    [Authorize(Policy = "HRM.Payroll.View")]
    public async Task<ActionResult<SalaryStructureDto>> Get(
        Guid employeeId,
        CancellationToken cancellationToken)
    {
        var result = await _service.GetByEmployeeAsync(
            GetCurrentUserId(),
            employeeId,
            cancellationToken);

        if (result is null)
            return NotFound();

        return Ok(result);
    }

    [HttpPost]
    [Authorize(Policy = "HRM.Payroll.Approve")]
    public async Task<ActionResult<SalaryStructureDto>> CreateOrUpdate(
        UpdateSalaryStructureRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _service.CreateOrUpdateAsync(
            GetCurrentUserId(),
            request,
            cancellationToken);

        return Ok(result);
    }

    private Guid GetCurrentUserId()
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(value, out var userId))
        {
            throw new PayrollManagementException(
                "Current user identity is missing or invalid.");
        }

        return userId;
    }
}

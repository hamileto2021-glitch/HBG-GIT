using System.Security.Claims;
using CSM.Application.Common.Security;
using CSM.Application.Payroll.Calculations;
using CSM.Application.Payroll.Calculations.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/payroll/calculations")]
[Authorize]
public sealed class PayrollCalculationsController : ControllerBase
{
    private readonly IPayrollCalculationService _service;

    public PayrollCalculationsController(
        IPayrollCalculationService service)
    {
        _service = service;
    }

    [HttpPost]
    [Authorize(Policy = "HRM.Payroll.Approve")]
    public async Task<ActionResult<PayrollCalculationResponse>> Calculate(
        CalculatePayrollRequest request,
        CancellationToken cancellationToken)
    {
        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdValue, out var currentUserId))
        {
            return Unauthorized();
        }

        var result = await _service.CalculateAsync(
            currentUserId,
            request,
            cancellationToken);

        return Ok(result);
    }
}
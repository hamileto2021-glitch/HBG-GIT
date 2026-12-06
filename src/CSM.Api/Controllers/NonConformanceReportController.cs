using System.Security.Claims;
using CSM.Application.Features.Compliance.NonConformanceReports;
using CSM.Infrastructure.Features.Compliance.NonConformanceReports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public class NonConformanceReportController : ControllerBase
{
    private readonly NonConformanceReportService _service;

    public NonConformanceReportController(
        NonConformanceReportService service)
    {
        _service = service;
    }

    private Guid UserId =>
        Guid.TryParse(
            User.FindFirstValue(ClaimTypes.NameIdentifier),
            out var userId)
            ? userId
            : throw new UnauthorizedAccessException(
                "Authenticated user identifier is invalid.");

    [HttpGet]
    public async Task<ActionResult<List<NonConformanceReportResponse>>> GetAll(
        CancellationToken ct)
    {
        return Ok(await _service.GetAllAsync(UserId, ct));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<NonConformanceReportResponse>> GetById(
        Guid id,
        CancellationToken ct)
    {
        var item = await _service.GetByIdAsync(UserId, id, ct);

        if (item is null)
            return NotFound();

        return Ok(item);
    }

    [HttpPost]
    public async Task<ActionResult<NonConformanceReportResponse>> Create(
        CreateNonConformanceReportRequest request,
        CancellationToken ct)
    {
        var result = await _service.CreateAsync(UserId, request, ct);

        return CreatedAtAction(
            nameof(GetById),
            new { id = result.Id },
            result);
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<NonConformanceReportResponse>> Update(
        Guid id,
        UpdateNonConformanceReportRequest request,
        CancellationToken ct)
    {
        var result = await _service.UpdateAsync(UserId, id, request, ct);

        return Ok(result);
    }
}

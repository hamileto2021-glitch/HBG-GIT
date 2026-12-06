using System.Security.Claims;
using CSM.Application.Features.Compliance.QualityChecklists;
using CSM.Infrastructure.Features.Compliance.QualityChecklists;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public class QualityChecklistController : ControllerBase
{
    private readonly QualityChecklistService _service;

    public QualityChecklistController(QualityChecklistService service)
    {
        _service = service;
    }

    private Guid UserId =>
        Guid.TryParse(
            User.FindFirstValue(ClaimTypes.NameIdentifier),
            out var userId)
            ? userId
            : throw new UnauthorizedAccessException(
                "Authenticated user ID is invalid.");

    [HttpGet]
    public async Task<ActionResult<List<QualityChecklistResponse>>> GetAll(
        CancellationToken ct)
    {
        return Ok(await _service.GetAllAsync(UserId, ct));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<QualityChecklistResponse>> GetById(
        Guid id,
        CancellationToken ct)
    {
        var result = await _service.GetByIdAsync(UserId, id, ct);

        if (result == null)
            return NotFound();

        return Ok(result);
    }

    [HttpPost]
    public async Task<ActionResult<QualityChecklistResponse>> Create(
        CreateQualityChecklistRequest request,
        CancellationToken ct)
    {
        var result = await _service.CreateAsync(UserId, request, ct);

        return CreatedAtAction(
            nameof(GetById),
            new { id = result.Id },
            result);
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<QualityChecklistResponse>> Update(
        Guid id,
        UpdateQualityChecklistRequest request,
        CancellationToken ct)
    {
        var result = await _service.UpdateAsync(
            UserId, id, request, ct);

        return Ok(result);
    }
}

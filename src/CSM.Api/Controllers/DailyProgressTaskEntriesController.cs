using System.Security.Claims;
using CSM.Application.Projects.DailyProgressTaskEntries;
using CSM.Application.Projects.DailyProgressTaskEntries.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class DailyProgressTaskEntriesController : ControllerBase
{
    private readonly IDailyProgressTaskEntryService _service;

    private Guid CurrentUserId
    {
        get
        {
            var value = User.FindFirstValue(ClaimTypes.NameIdentifier);

            if (!Guid.TryParse(value, out var userId))
                throw new UnauthorizedAccessException("The authenticated user ID is invalid.");

            return userId;
        }
    }

    public DailyProgressTaskEntriesController(
        IDailyProgressTaskEntryService service)
    {
        _service = service;
    }

    [HttpPost]
    public async Task<IActionResult> Create(
        CreateDailyProgressTaskEntryRequest request)
    {
        var userId = CurrentUserId;

        var result = await _service.CreateAsync(userId, request);

        return Ok(result);
    }

    [HttpPost("with-equipment")]
    public async Task<IActionResult> CreateWithEquipment(
        CreateDailyProgressTaskEntryWithEquipmentRequest request)
    {
        var userId = CurrentUserId;
        var result = await _service.CreateWithEquipmentAsync(userId, request);
        return Ok(result);
    }

    [HttpGet("{logId:guid}")]
    public async Task<IActionResult> Get(Guid logId)
    {
        var userId = CurrentUserId;

        var result = await _service.GetByLogAsync(userId, logId);

        return Ok(result);
    }

    [HttpPost("equipment")]
    public async Task<IActionResult> AddEquipment(
        CreateEquipmentEntryRequest request)
    {
        var userId = CurrentUserId;

        return Ok(await _service.AddEquipmentAsync(userId, request));
    }

    [HttpGet("{taskEntryId:guid}/equipment")]
    public async Task<IActionResult> GetEquipment(Guid taskEntryId)
    {
        var userId = CurrentUserId;

        return Ok(await _service.GetEquipmentAsync(userId, taskEntryId));
    }
}
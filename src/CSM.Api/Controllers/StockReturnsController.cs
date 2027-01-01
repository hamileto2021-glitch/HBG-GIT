using System.Security.Claims;
using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Dtos;
using CSM.Application.Common.Security;
using CSM.Application.Inventory.StockReturns;
using CSM.Application.Inventory.StockReturns.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class StockReturnsController : ControllerBase
{
    private readonly IStockReturnService _stockReturnService;

    public StockReturnsController(
        IStockReturnService stockReturnService)
    {
        _stockReturnService = stockReturnService;
    }

    [HttpGet]
    [Authorize(Policy = "Procurement.Inventory.View")]
    public async Task<ActionResult<IReadOnlyCollection<StockReturnResponse>>> GetAll(
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _stockReturnService.GetAllAsync(
                GetCurrentUserId(),
                cancellationToken);

            return Ok(result);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("paged")]
    [Authorize(Policy = "Procurement.Inventory.View")]
    public async Task<ActionResult<PagedResponse<StockReturnResponse>>> GetPaged(
        [FromQuery] Guid? constructionSiteId = null,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default,
        [FromQuery] bool companyOnly = false)
    {
        try
        {
            var result = await _stockReturnService.GetPagedAsync(
                GetCurrentUserId(), constructionSiteId, pageNumber, pageSize, cancellationToken, companyOnly);
            return Ok(result);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("{stockReturnId:guid}")]
    [Authorize(Policy = "Procurement.Inventory.View")]
    public async Task<ActionResult<StockReturnResponse>> GetById(
        Guid stockReturnId,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _stockReturnService.GetByIdAsync(
                GetCurrentUserId(),
                stockReturnId,
                cancellationToken);

            return Ok(result);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPost]
    [Authorize(Policy = "Procurement.Inventory.Adjust")]
    public async Task<ActionResult<StockReturnResponse>> Create(
        CreateStockReturnRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result =
                await _stockReturnService.CreateAsync(
                    GetCurrentUserId(),
                    request,
                    cancellationToken);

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
            User.FindFirstValue(
                ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(
                value,
                out var userId))
        {
            throw new StockReturnManagementException(
                "Invalid authenticated user.");
        }

        return userId;
    }
}

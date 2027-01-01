using System.Security.Claims;
using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Dtos;
using CSM.Application.Common.Security;
using CSM.Application.Inventory.StockTransfers;
using CSM.Application.Inventory.StockTransfers.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class StockTransfersController : ControllerBase
{
    private readonly IStockTransferService _stockTransferService;

    public StockTransfersController(
        IStockTransferService stockTransferService)
    {
        _stockTransferService = stockTransferService;
    }

    [HttpGet]
    [Authorize(Policy = "Procurement.Inventory.View")]
    public async Task<ActionResult<List<StockTransferResponse>>> GetAll(
        CancellationToken cancellationToken)
    {
        var result = await _stockTransferService.GetAllAsync(
            GetCurrentUserId(),
            cancellationToken);

        return Ok(result);
    }

    [HttpGet("paged")]
    [Authorize(Policy = "Procurement.Inventory.View")]
    public async Task<ActionResult<PagedResponse<StockTransferResponse>>> GetPaged(
        [FromQuery] Guid? constructionSiteId = null,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default,
        [FromQuery] bool companyOnly = false)
    {
        try
        {
            var result = await _stockTransferService.GetPagedAsync(
                GetCurrentUserId(), constructionSiteId, pageNumber, pageSize, cancellationToken, companyOnly);
            return Ok(result);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPost]
    [Authorize(Policy = "Procurement.Inventory.Adjust")]
    public async Task<ActionResult<StockTransferResponse>> Create(
        CreateStockTransferRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _stockTransferService.CreateAsync(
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
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(value, out var userId))
        {
            throw new UnauthorizedAccessException(
                "Authenticated user identifier is invalid.");
        }

        return userId;
    }
}

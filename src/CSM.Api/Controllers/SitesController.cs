using System.Security.Claims;
using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Security;
using CSM.Application.Sites;
using CSM.Application.Sites.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class SitesController : ControllerBase
{
    private readonly ISiteService _siteService;

    public SitesController(ISiteService siteService)
    {
        _siteService = siteService;
    }

    [HttpGet]
    [Authorize(Policy = "Sites.View")]
    public async Task<ActionResult<IReadOnlyCollection<SiteResponse>>> GetAll(
        CancellationToken cancellationToken)
    {
        try
        {
            var sites = await _siteService.GetAllAsync(
                GetCurrentUserId(),
                cancellationToken);

            return Ok(sites);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("operational-options")]
    public async Task<ActionResult<IReadOnlyCollection<SiteResponse>>>
        GetOperationalSites(
            CancellationToken cancellationToken)
    {
        try
        {
            var sites =
                await _siteService.GetOperationalSitesAsync(
                    GetCurrentUserId(),
                    cancellationToken);

            return Ok(sites);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(
                this, ex);
        }
    }

    [HttpGet("stock-transfer-options")]
    [Authorize(Policy = "Procurement.Inventory.Adjust")]
    public async Task<ActionResult<IReadOnlyCollection<SiteResponse>>> GetStockTransferOptions(
        CancellationToken cancellationToken)
    {
        try
        {
            var sites = await _siteService.GetStockTransferOptionsAsync(
                GetCurrentUserId(), cancellationToken);
            return Ok(sites);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("my-assigned")]
    [Authorize(Policy = "HRM.Attendance.Submit")]
    public async Task<ActionResult<IReadOnlyCollection<SiteResponse>>> GetMyAssignedSites(
        CancellationToken cancellationToken)
    {
        try
        {
            var sites = await _siteService.GetMyAssignedSitesAsync(
                GetCurrentUserId(),
                cancellationToken);

            return Ok(sites);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("{siteId:guid}")]
    [Authorize(Policy = "Sites.View")]
    public async Task<ActionResult<SiteResponse>> GetById(
        Guid siteId,
        CancellationToken cancellationToken)
    {
        try
        {
            var site = await _siteService.GetByIdAsync(
                GetCurrentUserId(),
                siteId,
                cancellationToken);

            return Ok(site);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPost]
    [Authorize(Policy = "Sites.Manage")]
    public async Task<ActionResult<SiteResponse>> Create(
        CreateSiteRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var site = await _siteService.CreateAsync(
                GetCurrentUserId(),
                request,
                cancellationToken);

            return CreatedAtAction(
                nameof(GetById),
                new { siteId = site.Id },
                site);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPut("{siteId:guid}")]
    [Authorize(Policy = "Sites.Manage")]
    public async Task<ActionResult<SiteResponse>> Update(
        Guid siteId,
        UpdateSiteRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var site = await _siteService.UpdateAsync(
                GetCurrentUserId(),
                siteId,
                request,
                cancellationToken);

            return Ok(site);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPut("{siteId:guid}/status")]
    [Authorize(Policy = "Sites.Manage")]
    public async Task<ActionResult<SiteResponse>> ChangeStatus(
        Guid siteId,
        ChangeSiteStatusRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var site = await _siteService.ChangeStatusAsync(
                GetCurrentUserId(),
                siteId,
                request,
                cancellationToken);

            return Ok(site);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPut("{siteId:guid}/activate")]
    [Authorize(Policy = "Sites.Manage")]
    public async Task<IActionResult> Activate(
        Guid siteId,
        CancellationToken cancellationToken)
    {
        try
        {
            await _siteService.SetActiveStatusAsync(
                GetCurrentUserId(),
                siteId,
                true,
                cancellationToken);

            return NoContent();
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPut("{siteId:guid}/deactivate")]
    [Authorize(Policy = "Sites.Manage")]
    public async Task<IActionResult> Deactivate(
        Guid siteId,
        CancellationToken cancellationToken)
    {
        try
        {
            await _siteService.SetActiveStatusAsync(
                GetCurrentUserId(),
                siteId,
                false,
                cancellationToken);

            return NoContent();
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("assignment-options")]
    [Authorize(Policy = "Sites.View")]
    public async Task<ActionResult<IReadOnlyCollection<SiteResponse>>> GetAssignmentOptions(
        CancellationToken cancellationToken)
    {
        try
        {
            var sites = await _siteService.GetAssignmentOptionsAsync(
                GetCurrentUserId(),
                cancellationToken);

            return Ok(sites);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }





    [HttpGet("business-units")]
    [Authorize(Policy = "Sites.View")]
    public async Task<ActionResult<IReadOnlyCollection<BusinessUnitOptionResponse>>> GetBusinessUnits(
        [FromQuery] Guid companyId,
        CancellationToken cancellationToken)
    {
        try
        {
            var units = await _siteService.GetBusinessUnitsAsync(
                GetCurrentUserId(),
                companyId,
                cancellationToken);

            return Ok(units);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    private Guid GetCurrentUserId()
    {
        var value = User.FindFirstValue(
            ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(value, out var userId))
        {
            throw new SiteManagementException(
                "Authenticated user identifier is invalid.");
        }

        return userId;
    }
}
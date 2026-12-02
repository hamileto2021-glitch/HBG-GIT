using System.Security.Claims;
using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Security;
using CSM.Application.Procurement.Vendors;
using CSM.Application.Procurement.Vendors.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class VendorsController : ControllerBase
{
    private readonly IVendorService _vendorService;

    public VendorsController(
        IVendorService vendorService)
    {
        _vendorService = vendorService;
    }

    [HttpGet]
    [Authorize(Policy = "Procurement.Vendor.View")]
    public async Task<
        ActionResult<IReadOnlyCollection<VendorResponse>>> GetAll(
        [FromQuery] bool? isActive,
        CancellationToken cancellationToken)
    {
        try
        {
            var result =
                await _vendorService.GetAllAsync(
                    GetCurrentUserId(),
                    isActive,
                    cancellationToken);

            return Ok(result);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("{vendorId:guid}")]
    [Authorize(Policy = "Procurement.Vendor.View")]
    public async Task<ActionResult<VendorResponse>> GetById(
        Guid vendorId,
        CancellationToken cancellationToken)
    {
        try
        {
            var result =
                await _vendorService.GetByIdAsync(
                    GetCurrentUserId(),
                    vendorId,
                    cancellationToken);

            return Ok(result);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPost]
    public async Task<ActionResult<VendorResponse>> Create(
        [FromBody] CreateVendorRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result =
                await _vendorService.CreateAsync(
                    GetCurrentUserId(),
                    request,
                    cancellationToken);

            return CreatedAtAction(
                nameof(GetById),
                new { vendorId = result.Id },
                result);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPut("{vendorId:guid}")]
    public async Task<ActionResult<VendorResponse>> Update(
        Guid vendorId,
        [FromBody] UpdateVendorRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result =
                await _vendorService.UpdateAsync(
                    GetCurrentUserId(),
                    vendorId,
                    request,
                    cancellationToken);

            return Ok(result);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpDelete("{vendorId:guid}")]
    public async Task<IActionResult> Delete(
        Guid vendorId,
        CancellationToken cancellationToken)
    {
        try
        {
            await _vendorService.DeleteAsync(
                GetCurrentUserId(),
                vendorId,
                cancellationToken);

            return NoContent();
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    private Guid GetCurrentUserId()
    {
        var userId =
            User.FindFirstValue(
                ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(
                userId,
                out var parsedUserId))
        {
            throw new VendorManagementException(
                "Authenticated user identifier is invalid.");
        }

        return parsedUserId;
    }
}

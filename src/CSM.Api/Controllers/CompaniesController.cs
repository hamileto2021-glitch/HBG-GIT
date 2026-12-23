using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Security;
using CSM.Application.Companies;
using CSM.Application.Companies.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using CSM.Application.CompanySettings;
using CSM.Application.CompanySettings.Dtos;
using CSM.Domain.Constants;
using System.Security.Claims;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = AppPolicies.CompanyManagement)]
[Authorize(Roles = AppRoles.SuperAdmin)]
public sealed class CompaniesController : ControllerBase
{
    private readonly ICompanyService _companyService;
    private readonly ICompanySettingsService _companySettingsService;
    private readonly ICustomerOnboardingService _customerOnboardingService;

    public CompaniesController(
        ICompanyService companyService,
        ICompanySettingsService companySettingsService,
        ICustomerOnboardingService customerOnboardingService)
    {
        _companyService = companyService;
        _companySettingsService = companySettingsService;
        _customerOnboardingService = customerOnboardingService;
    }

    [HttpPost("provision")]
    public async Task<ActionResult<ProvisionCustomerResponse>> Provision(
        ProvisionCustomerRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _customerOnboardingService.ProvisionAsync(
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

    [HttpGet]
    public async Task<ActionResult<IReadOnlyCollection<CompanyResponse>>> GetAll(
        CancellationToken cancellationToken)
    {
        try
        {
            var companies =
                await _companyService.GetAllAsync(
                    GetCurrentUserId(),
                    cancellationToken);

            return Ok(companies);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("lookup")]
    public async Task<ActionResult<IReadOnlyList<CompanyLookupDto>>> GetLookup(
        CancellationToken cancellationToken)
    {
        var companies = await _companySettingsService
            .GetCompaniesAsync(cancellationToken);

        return Ok(companies);
    }

    [HttpGet("{companyId:guid}")]
    public async Task<ActionResult<CompanyResponse>> GetById(
        Guid companyId,
        CancellationToken cancellationToken)
    {
        try
        {
            var company =
                await _companyService.GetByIdAsync(
                    GetCurrentUserId(),
                    companyId,
                    cancellationToken);

            return Ok(company);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPost]
    public async Task<ActionResult<CompanyResponse>> Create(
        CreateCompanyRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var company =
                await _companyService.CreateAsync(
                    GetCurrentUserId(),
                    request,
                    cancellationToken);

            return CreatedAtAction(
                nameof(GetById),
                new { companyId = company.Id },
                company);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPut("{companyId:guid}")]
    public async Task<ActionResult<CompanyResponse>> Update(
        Guid companyId,
        UpdateCompanyRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var company =
                await _companyService.UpdateAsync(
                    GetCurrentUserId(),
                    companyId,
                    request,
                    cancellationToken);

            return Ok(company);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPut("{companyId:guid}/activate")]
    public async Task<IActionResult> Activate(
        Guid companyId,
        CancellationToken cancellationToken)
    {
        try
        {
            await _companyService.SetActiveStatusAsync(
                GetCurrentUserId(),
                companyId,
                true,
                cancellationToken);

            return NoContent();
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPut("{companyId:guid}/deactivate")]
    public async Task<IActionResult> Deactivate(
        Guid companyId,
        CancellationToken cancellationToken)
    {
        try
        {
            await _companyService.SetActiveStatusAsync(
                GetCurrentUserId(),
                companyId,
                false,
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
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(value, out var userId))
        {
            throw new CompanyManagementException(
                "Invalid authenticated user.",
                ManagementErrorType.Forbidden);
        }

        return userId;
    }

}
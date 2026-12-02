using System.Security.Claims;
using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Security;
using CSM.Application.Finance.Budgets;
using CSM.Application.Finance.Budgets.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CSM.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class BudgetsController : ControllerBase
{
    private readonly IBudgetService _budgetService;

    public BudgetsController(
        IBudgetService budgetService)
    {
        _budgetService = budgetService;
    }

    [HttpGet]
    [Authorize(Policy = "Finance.Budget.View")]
    public async Task<
        ActionResult<IReadOnlyCollection<BudgetResponse>>> GetAll(
        CancellationToken cancellationToken)
    {
        try
        {
            var budgets = await _budgetService.GetAllAsync(
                GetCurrentUserId(),
                cancellationToken);

            return Ok(budgets);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("~/api/ConstructionSites/{siteId:guid}/budgets")]
    [Authorize(Policy = "Finance.Budget.View")]
    public async Task<ActionResult<IReadOnlyCollection<BudgetResponse>>> GetBySite(
        Guid siteId,
        CancellationToken cancellationToken)
    {
        try
        {
            var budgets = await _budgetService.GetBySiteAsync(
                GetCurrentUserId(),
                siteId,
                cancellationToken);

            return Ok(budgets);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = "Finance.Budget.View")]
    public async Task<ActionResult<BudgetResponse>> GetById(
        Guid id,
        CancellationToken cancellationToken)
    {
        try
        {
            var budget = await _budgetService.GetByIdAsync(
                GetCurrentUserId(),
                id,
                cancellationToken);

            return Ok(budget);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }


    [HttpPost]
    [Authorize(Policy = "Finance.Budget.Manage")]
    public async Task<ActionResult<BudgetResponse>> Create(
        CreateBudgetRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var budget = await _budgetService.CreateAsync(
                GetCurrentUserId(),
                request,
                cancellationToken);

            return CreatedAtAction(
                nameof(GetById),
                new { id = budget.Id },
                budget);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPut("{budgetId:guid}")]
    [Authorize(Policy = "Finance.Budget.Manage")]
    public async Task<ActionResult<BudgetResponse>> Update(
        Guid budgetId,
        UpdateBudgetRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var budget = await _budgetService.UpdateAsync(
                GetCurrentUserId(),
                budgetId,
                request,
                cancellationToken);

            return Ok(budget);
        }
        catch (ManagementException ex)
        {
            return ManagementExceptionHttp.ToActionResult(this, ex);
        }
    }

    [HttpPut("{budgetId:guid}/status")]
    [Authorize(Policy = "Finance.Budget.Manage")]
    public async Task<ActionResult<BudgetResponse>> ChangeStatus(
        Guid budgetId,
        ChangeBudgetStatusRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var budget = await _budgetService.ChangeStatusAsync(
                GetCurrentUserId(),
                budgetId,
                request,
                cancellationToken);

            return Ok(budget);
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
            throw new BudgetManagementException(
                "Authenticated user identifier is invalid.");
        }

        return userId;
    }
}

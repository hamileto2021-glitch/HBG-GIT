using CSM.Application.Common.Dtos;
using CSM.Application.Inventory.StockIssues.Dtos;

namespace CSM.Application.Inventory.StockIssues;

public interface IStockIssueService
{
    Task<IReadOnlyCollection<StockIssueResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default);

    Task<PagedResponse<StockIssueResponse>> GetPagedAsync(
        Guid currentUserId,
        Guid? constructionSiteId = null,
        int pageNumber = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default,
        bool companyOnly = false);

    Task<StockIssueResponse> GetByIdAsync(
        Guid currentUserId,
        Guid stockMovementId,
        CancellationToken cancellationToken = default);

    Task<StockIssueResponse> CreateAsync(
        Guid currentUserId,
        CreateStockIssueRequest request,
        CancellationToken cancellationToken = default);
}

using CSM.Application.Common.Dtos;
using CSM.Application.Inventory.StockBalances.Dtos;

namespace CSM.Application.Inventory.StockBalances;

public interface IStockBalanceService
{
    Task<IReadOnlyCollection<StockBalanceResponse>> GetAllAsync(
        Guid currentUserId,
        Guid? constructionSiteId = null,
        Guid? materialId = null,
        CancellationToken cancellationToken = default);

    Task<PagedResponse<StockBalanceResponse>> GetPagedAsync(
        Guid currentUserId,
        Guid? constructionSiteId = null,
        Guid? materialId = null,
        int pageNumber = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default,
        bool companyOnly = false);

    Task<StockBalanceResponse> GetByIdAsync(
        Guid currentUserId,
        Guid stockItemId,
        CancellationToken cancellationToken = default);
}

using CSM.Application.Common.Dtos;
using CSM.Application.Inventory.StockAdjustments.Dtos;

namespace CSM.Application.Inventory.StockAdjustments;

public interface IStockAdjustmentService
{
    Task<StockAdjustmentResponse> CreateAsync(
        Guid currentUserId,
        CreateStockAdjustmentRequest request,
        CancellationToken cancellationToken = default);

    Task<List<StockAdjustmentResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default);

    Task<PagedResponse<StockAdjustmentResponse>> GetPagedAsync(
        Guid currentUserId,
        Guid? constructionSiteId = null,
        int pageNumber = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default,
        bool companyOnly = false);
}

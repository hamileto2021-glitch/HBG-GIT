using CSM.Application.Common.Dtos;
using CSM.Application.Inventory.StockTransfers.Dtos;


namespace CSM.Application.Inventory.StockTransfers;

public interface IStockTransferService
{
    Task<List<StockTransferResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default);

    Task<PagedResponse<StockTransferResponse>> GetPagedAsync(
        Guid currentUserId,
        Guid? constructionSiteId = null,
        int pageNumber = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default,
        bool companyOnly = false);

    Task<StockTransferResponse> CreateAsync(
        Guid currentUserId,
        CreateStockTransferRequest request,
        CancellationToken cancellationToken = default);
}
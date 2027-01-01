using CSM.Web.Models.Procurement;

namespace CSM.Web.Services;

public interface IInventoryService
{
    Task<CSM.Web.Models.PagedResponse<StockBalanceResponse>> GetPagedStockBalancesAsync(
        Guid? constructionSiteId, int pageNumber = 1, int pageSize = 20, bool companyOnly = false);

    Task<CSM.Web.Models.PagedResponse<StockMovementResponse>> GetPagedStockMovementsAsync(
        Guid? constructionSiteId, int pageNumber = 1, int pageSize = 20, bool companyOnly = false);

    Task<CSM.Web.Models.PagedResponse<StockTransferResponse>> GetPagedStockTransfersAsync(
        Guid? constructionSiteId, int pageNumber = 1, int pageSize = 20, bool companyOnly = false);

    Task<CSM.Web.Models.PagedResponse<StockAdjustmentResponse>> GetPagedStockAdjustmentsAsync(
        Guid? constructionSiteId, int pageNumber = 1, int pageSize = 20, bool companyOnly = false);

    Task<CSM.Web.Models.PagedResponse<StockIssueResponse>> GetPagedStockIssuesAsync(
        Guid? constructionSiteId, int pageNumber = 1, int pageSize = 20, bool companyOnly = false);

    Task<CSM.Web.Models.PagedResponse<StockReturnResponse>> GetPagedStockReturnsAsync(
        Guid? constructionSiteId, int pageNumber = 1, int pageSize = 20, bool companyOnly = false);
    Task<List<CSM.Web.Models.Procurement.StockBalanceResponse>>
        GetStockBalancesAsync(
            Guid? constructionSiteId = null,
            Guid? materialId = null);

    Task<StockBalanceResponse?> GetStockBalanceAsync(
        Guid constructionSiteId,
        Guid materialId);

    Task<List<StockMovementResponse>> GetStockMovementsAsync(
        Guid? constructionSiteId = null,
        Guid? materialId = null);

    Task<StockMovementResponse?> GetStockMovementAsync(Guid id);

    Task<List<StockBalanceResponse>> GetStockBySiteAsync(Guid siteId);

    Task<bool> CreateStockTransferAsync(StockTransferCreateRequest request);

    Task<List<StockTransferResponse>> GetStockTransfersAsync();

    Task<bool> CreateStockAdjustmentAsync(
        StockAdjustmentCreateRequest request);

        Task<List<StockAdjustmentResponse>> GetStockAdjustmentsAsync();

        Task<List<StockIssueResponse>> GetStockIssuesAsync();

        Task<bool> CreateStockIssueAsync(
            CreateStockIssueRequest request);

            Task<bool> CreateDailyMaterialUsageAsync(
                CreateDailyMaterialUsageRequest request);

        Task<List<DailyMaterialUsageResponse>> GetDailyMaterialUsageAsync();

        Task<List<StockReturnResponse>> GetStockReturnsAsync();

        Task<bool> CreateStockReturnAsync(CreateStockReturnRequest request);
}
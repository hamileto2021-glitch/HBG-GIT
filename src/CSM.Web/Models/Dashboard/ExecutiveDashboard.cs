namespace CSM.Web.Models.Dashboard;

public class ExecutiveDashboard
{
    public int? ActiveProjects { get; set; }
    public int? CompletedProjects { get; set; }

    public decimal? TotalBudget { get; set; }
    public decimal? TotalExpenses { get; set; }

    public decimal? BudgetUtilization { get; set; }

    public int? OpenDelays { get; set; }

    public int? TotalEmployees { get; set; }

    public int? LowStockItems { get; set; }

    public int? OpenSafetyIncidents { get; set; }

    public DateTime GeneratedAtUtc { get; set; }

    public List<PurchaseOrderDashboardReminder> PurchaseOrderPaymentReminders { get; set; } = [];
    public List<PurchaseOrderDashboardReminder> PurchaseOrderMaterialReminders { get; set; } = [];
}
public class PurchaseOrderDashboardReminder
{
    public Guid PurchaseOrderId { get; set; }
    public string PurchaseOrderNumber { get; set; } = string.Empty;
    public string VendorName { get; set; } = string.Empty;
    public string? SiteName { get; set; }
    public decimal OutstandingAmount { get; set; }
    public int RemainingMaterialLineCount { get; set; }
    public decimal TotalRemainingQuantity { get; set; }
    public List<string> RemainingMaterialNames { get; set; } = [];
}

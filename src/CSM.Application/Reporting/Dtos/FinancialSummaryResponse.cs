namespace CSM.Application.Reporting.Dtos;

public sealed record FinancialSummaryResponse(
    decimal TotalBudget,
    decimal TotalExpenses,
    decimal ExpenseRecords,
    decimal FuelCosts,
    decimal EquipmentMaintenanceCosts,
    decimal RentalCosts,
    decimal PayrollPaid,
    decimal RemainingBudget,
    decimal BudgetUsedPercent,
    decimal TotalInvoiced,
    decimal TotalVendorBills,
    decimal PaidInvoices,
    decimal TotalFinancialActivity,
    decimal OutstandingReceivables,
    decimal OutstandingPayables,
    decimal PurchaseOrderPayments,
    decimal PettyCashOpeningBalance,
    decimal PettyCashIn,
    decimal PettyCashOut,
    decimal PettyCashBalance,
    int ActivePettyCashAccounts);

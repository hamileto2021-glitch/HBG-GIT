using System.ComponentModel.DataAnnotations;

namespace CSM.Application.Finance.PettyCashTransactions.Dtos;

public sealed class CreatePettyCashTransactionRequest
{
    public Guid PettyCashAccountId { get; set; }

    [Required]
    [RegularExpression("(?i)^\\s*(CashIn|CashOut)\\s*$", ErrorMessage = "Transaction type must be CashIn or CashOut.")]
    public string TransactionType { get; set; } = string.Empty;

    [Required]
    [StringLength(100)]
    public string ReferenceNumber { get; set; } = string.Empty;

    [Range(typeof(decimal), "0.01", "999999999")]
    public decimal Amount { get; set; }

    [Required]
    [StringLength(1000)]
    public string Description { get; set; } = string.Empty;

    [StringLength(2000)]
    public string? Remarks { get; set; }

    public Guid? CostCodeId { get; set; }
}
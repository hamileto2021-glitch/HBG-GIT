namespace CSM.Application.Finance.Summaries;

public sealed class FinancialCurrencyIntegrityException : Exception
{
    public FinancialCurrencyIntegrityException(string message)
        : base(message)
    {
    }
}

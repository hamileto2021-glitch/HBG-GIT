namespace CSM.Application.Common.Exceptions;

public sealed class ContractorManagementException : ManagementException
{
    public ContractorManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}

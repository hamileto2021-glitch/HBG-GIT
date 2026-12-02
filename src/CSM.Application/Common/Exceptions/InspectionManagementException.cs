namespace CSM.Application.Common.Exceptions;

public sealed class InspectionManagementException : ManagementException
{
    public InspectionManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}

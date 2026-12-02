namespace CSM.Application.Common.Exceptions;

public sealed class MilestoneManagementException : ManagementException
{
    public MilestoneManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
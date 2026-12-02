namespace CSM.Application.Common.Exceptions;

public sealed class UserManagementException : ManagementException
{
    public UserManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}
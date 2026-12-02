namespace CSM.Application.Common.Exceptions;

public sealed class EquipmentManagementException : ManagementException
{
    public EquipmentManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}

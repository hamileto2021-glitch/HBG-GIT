namespace CSM.Application.Common.Exceptions;

public sealed class EquipmentDowntimeManagementException
    : ManagementException
{
    public EquipmentDowntimeManagementException(string message, ManagementErrorType errorType = ManagementErrorType.Validation)
        : base(message, errorType)
    {
    }
}

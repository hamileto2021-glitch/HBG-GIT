using System;
using System.Threading;
using System.Threading.Tasks;

namespace CSM.Application.Common.Audit;

public interface IAuditService
{
    void AddEvent(
        Guid userId,
        Guid companyId,
        string userName,
        string module,
        string action,
        string entityName,
        string entityId,
        string description,
        string? ipAddress);


Task LogAsync(
    Guid userId,
    Guid companyId,
    string userName,
    string module,
    string action,
    string entityName,
    string entityId,
    string description,
    string? ipAddress,
    CancellationToken cancellationToken);

}
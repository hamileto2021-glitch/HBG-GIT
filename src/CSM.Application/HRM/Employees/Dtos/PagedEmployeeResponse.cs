namespace CSM.Application.HRM.Employees.Dtos;

public sealed record PagedEmployeeResponse(
    IReadOnlyCollection<EmployeeResponse> Items,
    int PageNumber,
    int PageSize,
    int TotalCount,
    int TotalPages,
    bool HasPreviousPage,
    bool HasNextPage);

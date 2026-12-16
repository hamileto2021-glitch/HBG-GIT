using CSM.Application.Compliance.Reports;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public class ComplianceReportService
{
    private readonly ApplicationDbContext _db;

    public ComplianceReportService(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<ComplianceSummaryReportResponse> GetSummaryAsync(
        Guid? companyId,
        IReadOnlyCollection<Guid>? siteIds = null,
        CancellationToken cancellationToken = default)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        var inspections = await _db.Inspections
            .CountAsync(x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                             (siteIds == null || siteIds.Contains(x.ConstructionSiteId)), cancellationToken);

        var checklistItems = _db.InspectionChecklistItems
            .Where(x =>
                (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                (siteIds == null || (x.Inspection != null &&
                                     siteIds.Contains(x.Inspection.ConstructionSiteId))));

        var checklistTotals = await checklistItems
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Compliant = g.Count(x => x.IsCompliant == true),
                NonCompliant = g.Count(x => x.IsCompliant == false),
                Corrective = g.Count(x =>
                    x.IsCompliant == false && !x.IsResolved)
            })
            .SingleOrDefaultAsync(cancellationToken);

        var compliant = checklistTotals?.Compliant ?? 0;
        var nonCompliant = checklistTotals?.NonCompliant ?? 0;
        var corrective = checklistTotals?.Corrective ?? 0;

        var permitQuery = _db.Permits
            .Where(x =>
                (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                (siteIds == null || siteIds.Contains(x.ConstructionSiteId)));

        var permitTotals = await permitQuery
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Active = g.Count(x => x.Status == PermitStatus.Active),
                Expired = g.Count(x =>
                    x.ExpiryDate != null && x.ExpiryDate < today)
            })
            .SingleOrDefaultAsync(cancellationToken);

        var activePermits = permitTotals?.Active ?? 0;
        var expiredPermits = permitTotals?.Expired ?? 0;

        var incidents = await _db.SafetyIncidents
            .CountAsync(x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                             (siteIds == null || siteIds.Contains(x.ConstructionSiteId)), cancellationToken);

        var observations = await _db.SafetyObservations
            .CountAsync(x => (!companyId.HasValue || x.CompanyId == companyId.Value) &&
                             (siteIds == null || siteIds.Contains(x.ConstructionSiteId)), cancellationToken);

        return new ComplianceSummaryReportResponse(
            inspections,
            compliant,
            nonCompliant,
            corrective,
            activePermits,
            expiredPermits,
            incidents,
            observations);
    }
}

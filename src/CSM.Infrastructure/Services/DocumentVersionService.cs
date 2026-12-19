using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Security;
using CSM.Application.Compliance.Documents;
using CSM.Application.Compliance.Documents.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Compliance;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class DocumentVersionService : IDocumentVersionService
{
    private readonly ApplicationDbContext _dbContext;

    public DocumentVersionService(ApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyCollection<DocumentVersionResponse>>
        GetByDocumentAsync(
            Guid currentUserId,
            Guid documentId,
            CancellationToken cancellationToken)
    {
        var document = await GetDocumentAsync(
            currentUserId,
            documentId,
            requireManagePermission: false,
            cancellationToken);

        return await _dbContext.DocumentVersions
            .AsNoTracking()
            .Where(x => x.DocumentId == document.Id)
            .OrderByDescending(x => x.VersionNumber)
            .Select(x => new DocumentVersionResponse
            {
                Id = x.Id,
                DocumentId = x.DocumentId,
                VersionNumber = x.VersionNumber,
                FileName = x.FileName,
                StoragePath = x.StoragePath,
                ContentType = x.ContentType,
                FileSizeBytes = x.FileSizeBytes,
                RevisionNotes = x.RevisionNotes,
                IsCurrent = x.IsCurrent,
                UploadedByUserId = x.UploadedByUserId,
                CreatedAtUtc = x.CreatedAtUtc
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<DocumentVersionResponse> CreateAsync(
        Guid currentUserId,
        Guid documentId,
        CreateDocumentVersionRequest request,
        CancellationToken cancellationToken)
    {
        var document = await GetDocumentAsync(
            currentUserId,
            documentId,
            requireManagePermission: true,
            cancellationToken);

        var nextVersion = await _dbContext.DocumentVersions
            .Where(x => x.DocumentId == document.Id)
            .MaxAsync(
                x => (int?)x.VersionNumber,
                cancellationToken) ?? 0;

        await _dbContext.DocumentVersions
            .Where(x => x.DocumentId == document.Id && x.IsCurrent)
            .ExecuteUpdateAsync(
                s => s.SetProperty(v => v.IsCurrent, false),
                cancellationToken);

        var version = new DocumentVersion
        {
            DocumentId = document.Id,
            VersionNumber = nextVersion + 1,
            FileName = request.FileName,
            StoragePath = request.StoragePath,
            ContentType = request.ContentType,
            FileSizeBytes = request.FileSizeBytes,
            RevisionNotes = request.RevisionNotes,
            UploadedByUserId = currentUserId,
            IsCurrent = true,
            CreatedAtUtc = DateTime.UtcNow
        };

        _dbContext.DocumentVersions.Add(version);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return new DocumentVersionResponse
        {
            Id = version.Id,
            DocumentId = version.DocumentId,
            VersionNumber = version.VersionNumber,
            FileName = version.FileName,
            StoragePath = version.StoragePath,
            ContentType = version.ContentType,
            FileSizeBytes = version.FileSizeBytes,
            RevisionNotes = version.RevisionNotes,
            IsCurrent = version.IsCurrent,
            UploadedByUserId = version.UploadedByUserId,
            CreatedAtUtc = version.CreatedAtUtc
        };
    }

    public async Task<(Stream Stream, string FileName, string? ContentType)>
        DownloadAsync(
            Guid currentUserId,
            Guid documentId,
            Guid versionId,
            CancellationToken cancellationToken)
    {
        var document = await GetDocumentAsync(
            currentUserId,
            documentId,
            requireManagePermission: false,
            cancellationToken);

        var version = await _dbContext.DocumentVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == versionId && x.DocumentId == document.Id,
                cancellationToken)
            ?? throw new DocumentManagementException(
                "Document version not found.", ManagementErrorType.NotFound);

        var webRoot = Path.Combine(
            Directory.GetCurrentDirectory(),
            "wwwroot");

        var relativePath = version.StoragePath
            .TrimStart('/', '\\')
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);

        var fullPath = Path.GetFullPath(Path.Combine(webRoot, relativePath));
        var webRootFullPath = Path.GetFullPath(
            webRoot + Path.DirectorySeparatorChar);

        if (!fullPath.StartsWith(
                webRootFullPath,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new DocumentManagementException(
                "Invalid document storage path.");
        }

        if (!File.Exists(fullPath))
        {
            throw new DocumentManagementException(
                "Document version file was not found.",
                ManagementErrorType.NotFound);
        }

        var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            64 * 1024,
            useAsync: true);

        return (stream, version.FileName, version.ContentType);
    }

    private async Task<Document> GetDocumentAsync(
        Guid currentUserId,
        Guid documentId,
        bool requireManagePermission,
        CancellationToken cancellationToken)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        if (requireManagePermission)
        {
            EnsureCanManage(actor);
        }
        else
        {
            EnsureCanView(actor);
        }

        var documentQuery = _dbContext.Documents
            .AsNoTracking()
            .AsQueryable();

        if (IsSuperAdmin(actor))
        {
            documentQuery = documentQuery.IgnoreQueryFilters();
        }

        var document = await documentQuery
            .SingleOrDefaultAsync(
                x => x.Id == documentId && !x.IsDeleted,
                cancellationToken)
            ?? throw new DocumentManagementException(
                "Document not found.", ManagementErrorType.NotFound);

        EnsureCompanyAccess(actor, document.CompanyId);
        await EnsureDocumentSiteScopeAsync(
            actor,
            document.ConstructionSiteId,
            document.ProjectId,
            cancellationToken);

        return document;
    }

    private async Task<User> GetActorAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Users
            .IgnoreQueryFilters()
            .Include(user => user.UserRoles.Where(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted))
                .ThenInclude(userRole => userRole.Role)
                    .ThenInclude(role => role.GranularPermissions)
            .SingleOrDefaultAsync(
                user => user.Id == currentUserId &&
                        user.IsActive &&
                        !user.IsDeleted,
                cancellationToken)
            ?? throw new DocumentManagementException(
                "Authenticated user was not found or is inactive.",
                ManagementErrorType.Forbidden);
    }

    private static void EnsureCanView(User actor)
    {
        if (HasCompliancePermission(actor, GranularPermission.Compliance_View) ||
            HasCompliancePermission(actor, GranularPermission.Compliance_Manage))
        {
            return;
        }

        throw new DocumentManagementException(
            "You are not authorized to view documents.",
            ManagementErrorType.Forbidden);
    }

    private static void EnsureCanManage(User actor)
    {
        if (HasCompliancePermission(actor, GranularPermission.Compliance_Manage))
        {
            return;
        }

        throw new DocumentManagementException(
            "You are not authorized to manage documents.",
            ManagementErrorType.Forbidden);
    }

    private static bool HasCompliancePermission(
        User actor,
        GranularPermission permission)
    {
        return actor.UserRoles.Any(userRole =>
            !userRole.IsDeleted &&
            !userRole.Role.IsDeleted &&
            userRole.Role.GranularPermissions.Any(rolePermission =>
                rolePermission.Permission == permission));
    }

    private static void EnsureCompanyAccess(User actor, Guid companyId)
    {
        if (IsSuperAdmin(actor))
        {
            return;
        }

        if (!actor.CompanyId.HasValue || actor.CompanyId.Value != companyId)
        {
            throw new DocumentManagementException(
                "You are not authorized to access this document.",
                ManagementErrorType.Forbidden);
        }
    }

    private async Task EnsureDocumentSiteScopeAsync(
        User actor,
        Guid? siteId,
        Guid? projectId,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor))
        {
            return;
        }

        if (!actor.CompanyId.HasValue)
        {
            throw new DocumentManagementException(
                "Current user is not assigned to a company.",
                ManagementErrorType.Forbidden);
        }

        var assignedSiteIds = await UserSiteScope.GetActiveSiteIdsAsync(
            _dbContext,
            actor,
            actor.CompanyId.Value,
            cancellationToken);

        if (assignedSiteIds.Count == 0)
        {
            if (UserSiteScope.HasCompanyWideSiteAccess(actor))
            {
                return;
            }

            throw new DocumentManagementException(
                "You have no active site assignments.",
                ManagementErrorType.Forbidden);
        }

        var effectiveSiteId = siteId;
        if (!effectiveSiteId.HasValue && projectId.HasValue)
        {
            effectiveSiteId = await _dbContext.Projects
                .Where(project =>
                    project.Id == projectId.Value &&
                    project.CompanyId == actor.CompanyId.Value)
                .Select(project => (Guid?)project.ConstructionSiteId)
                .SingleOrDefaultAsync(cancellationToken);
        }

        if (!effectiveSiteId.HasValue ||
            !assignedSiteIds.Contains(effectiveSiteId.Value))
        {
            throw new DocumentManagementException(
                "This document is outside your assigned site scope.",
                ManagementErrorType.Forbidden);
        }
    }

    private static bool IsSuperAdmin(User actor)
    {
        return actor.UserRoles.Any(userRole =>
            !userRole.IsDeleted &&
            !userRole.Role.IsDeleted &&
            string.Equals(
                userRole.Role.Name,
                AppRoles.SuperAdmin,
                StringComparison.OrdinalIgnoreCase));
    }
}

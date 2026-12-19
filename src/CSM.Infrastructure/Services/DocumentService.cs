using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Security;
using CSM.Application.Compliance.Documents;
using CSM.Application.Compliance.Documents.Dtos;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Compliance;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using System.IO.Compression;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class DocumentService : IDocumentService
{
    private readonly ApplicationDbContext _dbContext;

    public DocumentService(ApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyCollection<DocumentResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        EnsureCanView(actor);

        var query = _dbContext.Documents
            .AsNoTracking()

            .AsQueryable();

        if (IsSuperAdmin(actor))
        {
            query = query.IgnoreQueryFilters();
        }
        else
        {
            query = query.Where(x => x.CompanyId == GetActorCompanyId(actor));
            var siteIds = await GetAuthorizedSiteIdsAsync(actor, cancellationToken);
            if (siteIds.Count > 0)
            {
                query = query.Where(document =>
                    (document.ConstructionSiteId.HasValue &&
                     siteIds.Contains(document.ConstructionSiteId.Value)) ||
                    (document.ProjectId.HasValue &&
                     _dbContext.Projects.Any(project =>
                         project.Id == document.ProjectId.Value &&
                         siteIds.Contains(project.ConstructionSiteId))));
            }
            else if (!UserSiteScope.HasCompanyWideSiteAccess(actor))
            {
                query = query.Where(_ => false);
            }
        }

        query = query.Where(x => !x.IsDeleted);

        return await (
            from d in query
            join s in _dbContext.ConstructionSites
                on d.ConstructionSiteId equals s.Id into sites
            from site in sites.DefaultIfEmpty()
            orderby d.CreatedAtUtc descending
            select new DocumentResponse
            {
                Id = d.Id,
                CompanyId = d.CompanyId,

                ConstructionSiteId = d.ConstructionSiteId,
                ConstructionSiteName = site != null ? site.Name : null,

                DocumentNumber = d.DocumentNumber,
                Name = d.Name,
                DocumentType = d.DocumentType,

                DrawingNumber = d.DrawingNumber,
                SheetNumber = d.SheetNumber,
                Discipline = d.Discipline,
                DrawingStatus = d.DrawingStatus,
                CurrentRevision = d.CurrentRevision,

                FileName = d.FileName,
                StoragePath = d.StoragePath,
                ContentType = d.ContentType,
                FileSizeBytes = d.FileSizeBytes,

                ProjectId = d.ProjectId,
                EmployeeId = d.EmployeeId,
                RelatedEntityId = d.RelatedEntityId,
                RelatedEntityType = d.RelatedEntityType,

                IssueDate = d.IssueDate,
                ExpiryDate = d.ExpiryDate,
                IsConfidential = d.IsConfidential,
                Description = d.Description,

                CreatedAtUtc = d.CreatedAtUtc,
                UpdatedAtUtc = d.UpdatedAtUtc
            }).ToListAsync(cancellationToken);
    }

    public async Task<DocumentResponse> GetByIdAsync(
        Guid currentUserId,
        Guid documentId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        EnsureCanView(actor);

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
            ?? throw new DocumentManagementException("Document was not found.", ManagementErrorType.NotFound);

        EnsureCompanyAccess(actor, document.CompanyId);
        await EnsureDocumentSiteScopeAsync(
            actor, document.ConstructionSiteId, document.ProjectId, cancellationToken);

        return Map(document);
    }

    public async Task<DocumentResponse> CreateAsync(
        Guid currentUserId,
        CreateDocumentRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        EnsureCanManage(actor);

        Guid companyId;

        if (IsSuperAdmin(actor))
        {
            if (!request.CompanyId.HasValue ||
                request.CompanyId.Value == Guid.Empty)
            {
                throw new DocumentManagementException(
                    "SuperAdmin must select a company to create a document.");
            }

            companyId = request.CompanyId.Value;

            var companyExists = await _dbContext.Companies
                .IgnoreQueryFilters()
                .AnyAsync(
                    x => x.Id == companyId && x.IsActive && !x.IsDeleted,
                    cancellationToken);

            if (!companyExists)
            {
                throw new DocumentManagementException(
                    "The selected company was not found or is inactive.");
            }
        }
        else
        {
            companyId = GetActorCompanyId(actor);
        }

        var siteBelongsToCompany = !request.ConstructionSiteId.HasValue ||
            await _dbContext.ConstructionSites
                .IgnoreQueryFilters()
                .AnyAsync(
                x => x.Id == request.ConstructionSiteId.Value &&
                     x.CompanyId == companyId &&
                     !x.IsDeleted,
                cancellationToken);

        if (!siteBelongsToCompany)
        {
            throw new DocumentManagementException(
                "The selected construction site does not belong to the selected company.");
        }

        var project = request.ProjectId.HasValue
            ? await _dbContext.Projects
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(x => x.Id == request.ProjectId.Value && !x.IsDeleted)
                .Select(x => new { x.CompanyId, x.ConstructionSiteId })
                .SingleOrDefaultAsync(cancellationToken)
            : null;

        if (request.ProjectId.HasValue &&
            (project == null || project.CompanyId != companyId))
        {
            throw new DocumentManagementException(
                "The selected project does not belong to the selected company.");
        }

        if (project != null &&
            request.ConstructionSiteId.HasValue &&
            project.ConstructionSiteId != request.ConstructionSiteId.Value)
        {
            throw new DocumentManagementException(
                "The selected project does not belong to the selected construction site.");
        }

        Validate(
            request.DocumentNumber,
            request.Name,
            request.FileName,
            request.StoragePath,
            request.FileSizeBytes,
            request.IssueDate,
            request.ExpiryDate);

        await EnsureDocumentSiteScopeAsync(
            actor, request.ConstructionSiteId, request.ProjectId, cancellationToken);

        var normalizedNumber = request.DocumentNumber.Trim();

        var duplicate = await _dbContext.Documents
            .IgnoreQueryFilters()
            .AnyAsync(
            x =>
                !x.IsDeleted &&
                x.CompanyId == companyId &&
                x.DocumentNumber == normalizedNumber,
            cancellationToken);

        if (duplicate)
        {
            throw new DocumentManagementException(
                "A document with this document number already exists in the company.");
        }

        var document = new Document
        {
            CompanyId = companyId,
            DocumentNumber = normalizedNumber,
            Name = request.Name.Trim(),
            DocumentType = request.DocumentType,

            DrawingNumber = request.DrawingNumber,
            SheetNumber = request.SheetNumber,
            Discipline = request.Discipline,
            DrawingStatus = request.DrawingStatus,
            CurrentRevision = request.CurrentRevision,

            FileName = request.FileName.Trim(),
            StoragePath = request.StoragePath.Trim(),
            ContentType = Clean(request.ContentType),
            FileSizeBytes = request.FileSizeBytes,

            ConstructionSiteId = request.ConstructionSiteId,
            ProjectId = request.ProjectId,
            EmployeeId = request.EmployeeId,
            RelatedEntityId = request.RelatedEntityId,
            RelatedEntityType = Clean(request.RelatedEntityType),

            IssueDate = request.IssueDate,
            ExpiryDate = request.ExpiryDate,

            IsConfidential = request.IsConfidential,
            Description = Clean(request.Description)
        };

        _dbContext.Documents.Add(document);

        await _dbContext.SaveChangesAsync(cancellationToken);

        var created = await _dbContext.Documents

            .AsNoTracking()
            .SingleAsync(
                x => x.Id == document.Id,
                cancellationToken);

        return Map(created);
    }

    public async Task<DocumentResponse> UpdateAsync(
        Guid currentUserId,
        Guid documentId,
        UpdateDocumentRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(currentUserId, cancellationToken);

        EnsureCanManage(actor);

        var documentQuery = _dbContext.Documents
            .AsQueryable();

        if (IsSuperAdmin(actor))
        {
            documentQuery = documentQuery.IgnoreQueryFilters();
        }

        var document = await documentQuery
            .SingleOrDefaultAsync(
                x => x.Id == documentId && !x.IsDeleted,
                cancellationToken)
            ?? throw new DocumentManagementException("Document was not found.", ManagementErrorType.NotFound);

        EnsureCompanyAccess(actor, document.CompanyId);
        await EnsureDocumentSiteScopeAsync(
            actor, document.ConstructionSiteId, document.ProjectId, cancellationToken);
        await EnsureDocumentSiteScopeAsync(
            actor, request.ConstructionSiteId, request.ProjectId, cancellationToken);

        Validate(
            request.DocumentNumber,
            request.Name,
            request.FileName,
            request.StoragePath,
            request.FileSizeBytes,
            request.IssueDate,
            request.ExpiryDate);

        var normalizedNumber = request.DocumentNumber.Trim();

        var duplicateQuery = _dbContext.Documents
            .AsQueryable();

        if (IsSuperAdmin(actor))
        {
            duplicateQuery = duplicateQuery.IgnoreQueryFilters();
        }

        var duplicate = await duplicateQuery.AnyAsync(
            x =>
                x.Id != document.Id &&
                !x.IsDeleted &&
                x.CompanyId == document.CompanyId &&
                x.DocumentNumber == normalizedNumber,
            cancellationToken);

        if (duplicate)
        {
            throw new DocumentManagementException(
                "A document with this document number already exists in the company.");
        }

        document.DocumentNumber = normalizedNumber;
        document.Name = request.Name.Trim();
        document.DocumentType = request.DocumentType;

        document.DrawingNumber = request.DrawingNumber;
        document.SheetNumber = request.SheetNumber;
        document.Discipline = request.Discipline;
        document.DrawingStatus = request.DrawingStatus;
        document.CurrentRevision = request.CurrentRevision;

        document.FileName = request.FileName.Trim();
        var fileName = Path.GetFileName(request.StoragePath);

        document.StoragePath = $"/uploads/documents/{fileName}";
        document.ContentType = Clean(request.ContentType);
        document.FileSizeBytes = request.FileSizeBytes;


        document.ProjectId = request.ProjectId;
        document.EmployeeId = request.EmployeeId;
        document.RelatedEntityId = request.RelatedEntityId;
        document.RelatedEntityType = Clean(request.RelatedEntityType);

        document.IssueDate = request.IssueDate;
        document.ExpiryDate = request.ExpiryDate;

        document.IsConfidential = request.IsConfidential;
        document.Description = Clean(request.Description);

        await _dbContext.SaveChangesAsync(cancellationToken);

        var updated = await _dbContext.Documents

            .AsNoTracking()
            .SingleAsync(
                x => x.Id == document.Id,
                cancellationToken);

        return Map(updated);
    }


public async Task<DocumentVersionResponse> UploadVersionAsync(
    Guid currentUserId,
    Guid documentId,
    Stream fileStream,
    string fileName,
    string? contentType,
    long fileSizeBytes,
    string? revisionNotes,
    CancellationToken cancellationToken = default)
{
    const long maxFileSizeBytes = 100_000_000;

    var actor = await GetActorAsync(currentUserId, cancellationToken);
    EnsureCanManage(actor);

    var documentQuery = _dbContext.Documents.AsQueryable();
    if (IsSuperAdmin(actor))
        documentQuery = documentQuery.IgnoreQueryFilters();

    var document = await documentQuery.SingleOrDefaultAsync(
        x => x.Id == documentId && !x.IsDeleted,
        cancellationToken)
        ?? throw new DocumentManagementException(
            "Document not found.", ManagementErrorType.NotFound);

    EnsureCompanyAccess(actor, document.CompanyId);
    await EnsureDocumentSiteScopeAsync(
        actor, document.ConstructionSiteId, document.ProjectId, cancellationToken);

    if (fileStream is null || !fileStream.CanRead)
        throw new DocumentManagementException("A readable document file is required.");

    var safeFileName = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/')).Trim();
    if (string.IsNullOrWhiteSpace(safeFileName) ||
        safeFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        throw new DocumentManagementException("The document file name is invalid.");

    var extension = Path.GetExtension(safeFileName).ToLowerInvariant();
    var allowedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx",
        ".jpg", ".jpeg", ".png", ".webp"
    };
    if (!allowedExtensions.Contains(extension))
        throw new DocumentManagementException(
            "Supported formats are PDF, Word, Excel, PowerPoint, JPEG, PNG, and WebP.");

    if (fileSizeBytes <= 0 || fileSizeBytes > maxFileSizeBytes)
        throw new DocumentManagementException("Document file must be between 1 byte and 100 MB.");

    var uploads = Path.Combine(
        Directory.GetCurrentDirectory(), "wwwroot", "uploads", "documents");
    Directory.CreateDirectory(uploads);

    var storedName = $"{Guid.NewGuid():N}{extension}";
    var temporaryPath = Path.Combine(uploads, $".{Guid.NewGuid():N}.upload");
    var fullPath = Path.Combine(uploads, storedName);
    var saved = false;

    try
    {
        long actualSize = 0;
        await using (var output = new FileStream(
            temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            64 * 1024, useAsync: true))
        {
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await fileStream.ReadAsync(
                buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
            {
                actualSize += read;
                if (actualSize > maxFileSizeBytes)
                    throw new DocumentManagementException("Document file cannot exceed 100 MB.");

                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
        }

        if (actualSize != fileSizeBytes)
            throw new DocumentManagementException(
                "Uploaded file size does not match the supplied file size.");

        var validatedContentType = await ValidateDocumentFileAsync(
            temporaryPath, extension, cancellationToken);

        var nextVersion = await _dbContext.DocumentVersions
            .Where(x => x.DocumentId == documentId)
            .CountAsync(cancellationToken) + 1;
        var currentVersions = await _dbContext.DocumentVersions
            .Where(x => x.DocumentId == documentId && x.IsCurrent)
            .ToListAsync(cancellationToken);

        File.Move(temporaryPath, fullPath);

        foreach (var currentVersion in currentVersions)
            currentVersion.IsCurrent = false;

        var version = new DocumentVersion
        {
            DocumentId = documentId,
            VersionNumber = nextVersion,
            FileName = safeFileName,
            StoragePath = $"/uploads/documents/{storedName}",
            ContentType = validatedContentType,
            FileSizeBytes = actualSize,
            RevisionNotes = revisionNotes,
            IsCurrent = true,
            CreatedAtUtc = DateTime.UtcNow
        };

        _dbContext.DocumentVersions.Add(version);
        document.CurrentRevision = version.VersionNumber.ToString();
        document.UpdatedAtUtc = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync(cancellationToken);
        saved = true;

        return new DocumentVersionResponse
        {
            Id = version.Id,
            VersionNumber = version.VersionNumber,
            FileName = version.FileName,
            StoragePath = version.StoragePath,
            ContentType = version.ContentType,
            FileSizeBytes = version.FileSizeBytes,
            RevisionNotes = version.RevisionNotes,
            IsCurrent = version.IsCurrent,
            CreatedAtUtc = version.CreatedAtUtc
        };
    }
    finally
    {
        if (File.Exists(temporaryPath))
            File.Delete(temporaryPath);
        if (!saved && File.Exists(fullPath))
            File.Delete(fullPath);
    }
}

private static async Task<string> ValidateDocumentFileAsync(
    string path,
    string extension,
    CancellationToken cancellationToken)
{
    var header = new byte[12];
    await using (var stream = new FileStream(
        path, FileMode.Open, FileAccess.Read, FileShare.Read,
        4096, useAsync: true))
    {
        var bytesRead = await stream.ReadAsync(header.AsMemory(), cancellationToken);
        if (bytesRead < 4)
            throw new DocumentManagementException("The uploaded document is empty or invalid.");
    }

    var isPdf = extension == ".pdf" && header.AsSpan(0, 5).SequenceEqual("%PDF-"u8);
    var isJpeg = extension is ".jpg" or ".jpeg" &&
        header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
    var isPng = extension == ".png" &&
        header.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
    var isWebp = extension == ".webp" &&
        header.AsSpan(0, 4).SequenceEqual("RIFF"u8) &&
        header.AsSpan(8, 4).SequenceEqual("WEBP"u8);
    var isLegacyOffice = extension is ".doc" or ".xls" or ".ppt" &&
        header.AsSpan(0, 8).SequenceEqual(
            new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 });

    if (isPdf) return "application/pdf";
    if (isJpeg) return "image/jpeg";
    if (isPng) return "image/png";
    if (isWebp) return "image/webp";
    if (isLegacyOffice)
    {
        return extension switch
        {
            ".doc" => "application/msword",
            ".xls" => "application/vnd.ms-excel",
            ".ppt" => "application/vnd.ms-powerpoint",
            _ => throw new DocumentManagementException("Unsupported legacy Office document.")
        };
    }

    var expectedEntry = extension switch
    {
        ".docx" => "word/document.xml",
        ".xlsx" => "xl/workbook.xml",
        ".pptx" => "ppt/presentation.xml",
        _ => null
    };

    if (expectedEntry is not null)
    {
        try
        {
            await using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read,
                4096, useAsync: true);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            if (archive.GetEntry("[Content_Types].xml") is not null &&
                archive.GetEntry(expectedEntry) is not null)
            {
                return extension switch
                {
                    ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                    ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
                    _ => throw new DocumentManagementException("Unsupported Office document.")
                };
            }
        }
        catch (InvalidDataException)
        {
            // The extension is Office Open XML, but the file is not a valid ZIP package.
        }
    }

    throw new DocumentManagementException(
        "The file contents do not match a supported document format.");
}

    private async Task<User> GetActorAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted))
                .ThenInclude(x => x.Role)
                    .ThenInclude(role => role.GranularPermissions)
            .SingleOrDefaultAsync(
                x => x.Id == currentUserId &&
                     x.IsActive &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new DocumentManagementException(
                "Authenticated user was not found or is inactive.");
    }

    private static void EnsureCanView(User actor)
    {
        if (HasCompliancePermission(actor, GranularPermission.Compliance_View) ||
            HasCompliancePermission(actor, GranularPermission.Compliance_Manage))
        {
            return;
        }

        throw new DocumentManagementException(
            "You are not authorized to view documents.");
    }

    private static void EnsureCanManage(User actor)
    {
        if (HasCompliancePermission(actor, GranularPermission.Compliance_Manage))
        {
            return;
        }

        throw new DocumentManagementException(
            "You are not authorized to manage documents.");
    }

    private static void EnsureCompanyAccess(User actor, Guid companyId)
    {
        if (IsSuperAdmin(actor))
            return;

        if (!actor.CompanyId.HasValue ||
            actor.CompanyId.Value != companyId)
        {
            throw new DocumentManagementException(
                "You are not authorized to access this document.");
        }
    }

    private static Guid GetActorCompanyId(User actor)
    {
        if (!actor.CompanyId.HasValue)
        {
            throw new DocumentManagementException(
                "Current user is not assigned to a company.");
        }

        return actor.CompanyId.Value;
    }

    private async Task EnsureDocumentSiteScopeAsync(
        User actor,
        Guid? siteId,
        Guid? projectId,
        CancellationToken cancellationToken)
    {
        if (IsSuperAdmin(actor)) return;
        var assignedSiteIds = await GetAuthorizedSiteIdsAsync(actor, cancellationToken);
        if (assignedSiteIds.Count == 0)
        {
            if (UserSiteScope.HasCompanyWideSiteAccess(actor))
            {
                return;
            }

            throw new DocumentManagementException(
                "You have no active site assignments.");
        }

        var effectiveSiteId = siteId;
        if (!effectiveSiteId.HasValue && projectId.HasValue)
        {
            effectiveSiteId = await _dbContext.Projects
                .Where(project => project.Id == projectId.Value &&
                                  project.CompanyId == actor.CompanyId)
                .Select(project => (Guid?)project.ConstructionSiteId)
                .SingleOrDefaultAsync(cancellationToken);
        }

        if (!effectiveSiteId.HasValue || !assignedSiteIds.Contains(effectiveSiteId.Value))
        {
            throw new DocumentManagementException(
                "Company-level documents and documents outside your assigned sites are not accessible.");
        }
    }

    private Task<List<Guid>> GetAuthorizedSiteIdsAsync(
        User actor,
        CancellationToken cancellationToken)
    {
        return UserSiteScope.GetActiveSiteIdsAsync(
            _dbContext,
            actor,
            GetActorCompanyId(actor),
            cancellationToken);
    }

    private static bool HasCompliancePermission(User actor, GranularPermission permission) =>
        actor.UserRoles.Any(userRole => !userRole.IsDeleted && !userRole.Role.IsDeleted &&
            userRole.Role.GranularPermissions.Any(rolePermission =>
                rolePermission.Permission == permission));

    private static bool IsSuperAdmin(User actor)
        => HasRole(actor, AppRoles.SuperAdmin);

    private static bool HasRole(User actor, string roleName)
    {
        return actor.UserRoles.Any(
            x =>
                !x.IsDeleted &&
                !x.Role.IsDeleted &&
                string.Equals(
                    x.Role.Name,
                    roleName,
                    StringComparison.OrdinalIgnoreCase));
    }

    private static void Validate(
        string documentNumber,
        string name,
        string fileName,
        string storagePath,
        long fileSizeBytes,
        DateOnly? issueDate,
        DateOnly? expiryDate)
    {
        if (string.IsNullOrWhiteSpace(documentNumber))
            throw new DocumentManagementException("Document number is required.");

        if (documentNumber.Trim().Length > 50)
            throw new DocumentManagementException("Document number cannot exceed 50 characters.");

        if (string.IsNullOrWhiteSpace(name))
            throw new DocumentManagementException("Document name is required.");

        if (name.Trim().Length > 250)
            throw new DocumentManagementException("Document name cannot exceed 250 characters.");

        if (string.IsNullOrWhiteSpace(fileName))
            throw new DocumentManagementException("File name is required.");

        if (fileName.Trim().Length > 255)
            throw new DocumentManagementException("File name cannot exceed 255 characters.");

        if (string.IsNullOrWhiteSpace(storagePath))
            throw new DocumentManagementException("Storage path is required.");

        if (storagePath.Trim().Length > 1000)
            throw new DocumentManagementException("Storage path cannot exceed 1000 characters.");

        if (fileSizeBytes < 0)
            throw new DocumentManagementException("File size cannot be negative.");

        if (issueDate.HasValue &&
            expiryDate.HasValue &&
            expiryDate.Value < issueDate.Value)
        {
            throw new DocumentManagementException(
                "Expiry date cannot be earlier than issue date.");
        }
    }

    private static string? Clean(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private static DocumentResponse Map(Document document)
    {
        return new DocumentResponse
        {
            Id = document.Id,
            CompanyId = document.CompanyId,
            ConstructionSiteName = null,
            DocumentNumber = document.DocumentNumber,
            Name = document.Name,
            DocumentType = document.DocumentType,

            DrawingNumber = document.DrawingNumber,
            SheetNumber = document.SheetNumber,
            Discipline = document.Discipline,
            DrawingStatus = document.DrawingStatus,
            CurrentRevision = document.CurrentRevision,

            FileName = document.FileName,
            StoragePath = document.StoragePath,
            ContentType = document.ContentType,
            FileSizeBytes = document.FileSizeBytes,

            ConstructionSiteId = document.ConstructionSiteId,
            ProjectId = document.ProjectId,
            EmployeeId = document.EmployeeId,
            RelatedEntityId = document.RelatedEntityId,
            RelatedEntityType = document.RelatedEntityType,

            IssueDate = document.IssueDate,
            ExpiryDate = document.ExpiryDate,
            IsConfidential = document.IsConfidential,
            Description = document.Description,

            CreatedAtUtc = document.CreatedAtUtc,
            UpdatedAtUtc = document.UpdatedAtUtc
        };
    }
}

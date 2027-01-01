using CSM.Application.Common.Exceptions;
using CSM.Application.Finance.Invoices.Dtos;
using CSM.Application.Finance.Payments.Dtos;
using CSM.Application.Finance.Summaries;
using CSM.Application.Procurement.PurchaseOrders.Dtos;
using CSM.Application.Procurement.GoodsReceipts.Dtos;
using CSM.Application.Inventory.StockTransfers.Dtos;
using CSM.Application.Inventory.StockAdjustments.Dtos;
using CSM.Application.Inventory.StockIssues.Dtos;
using CSM.Application.Inventory.StockReturns.Dtos;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Entities.Organization;
using CSM.Domain.Entities.Procurement;
using CSM.Domain.Entities.Finance;
using CSM.Domain.Enums;
using CSM.Infrastructure.Persistence;
using CSM.Infrastructure.Security;
using CSM.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

public sealed class CompanyOperationsIntegrationTests
{
    private static string Unique()
        => Guid.NewGuid().ToString("N")[..12];

    private static DateOnly Today
        => DateOnly.FromDateTime(DateTime.UtcNow);

    private static ApplicationDbContext OpenDatabase()
    {
        const string connection =
            "Host=127.0.0.1;Port=5432;" +
            "Database=CSM_PHASE2_TEST;Username=u0_a407";

        var builder = new NpgsqlConnectionStringBuilder(connection);

        if (builder.Database != "CSM_PHASE2_TEST" ||
            builder.Host != "127.0.0.1")
        {
            throw new InvalidOperationException(
                "Unsafe integration test database.");
        }

        var options =
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(builder.ConnectionString)
                .Options;

        return new ApplicationDbContext(options);
    }

    private sealed record Fixture(
        Guid CompanyId,
        Guid UserId,
        Guid SiteId,
        Guid MaterialId,
        Guid VendorId);

    private static async Task<Fixture> SeedAsync(
        ApplicationDbContext db)
    {
        var key = Unique();

        var company = new Company
        {
            Code = key,
            Name = "Integration " + key,
            Currency = "ETB",
            BaseCurrencyCode = "ETB",
            IsActive = true
        };

        db.Companies.Add(company);

        var role = await db.Roles
            .Include(x => x.GranularPermissions)
            .SingleOrDefaultAsync(
                x => x.Name == "CompanyAdmin");

        if (role is null)
        {
            role = new Role
            {
                Name = "CompanyAdmin",
                NormalizedName = "COMPANYADMIN"
            };

            db.Roles.Add(role);
        }

        foreach (var permission in
                 Enum.GetValues<GranularPermission>())
        {
            if (!role.GranularPermissions.Any(
                x => x.Permission == permission))
            {
                role.GranularPermissions.Add(
                    new RoleGranularPermission
                    {
                        Permission = permission
                    });
            }
        }

        var user = new User
        {
            CompanyId = company.Id,
            Email = key + "@integration.invalid",
            NormalizedEmail =
                (key + "@integration.invalid").ToUpperInvariant(),
            FirstName = "Integration",
            LastName = key,
            PasswordHash = "test-only-not-a-real-password",
            IsActive = true
        };

        user.UserRoles.Add(new UserRole
        {
            Role = role
        });

        var site = new ConstructionSite
        {
            CompanyId = company.Id,
            SiteCode = key,
            Name = "Test site " + key,
            IsActive = true
        };

        var material = new Material
        {
            CompanyId = company.Id,
            MaterialCode = key,
            Name = "Test cement",
            Category = "Construction",
            UnitOfMeasure = "Bag",
            IsActive = true
        };

        var vendor = new Vendor
        {
            CompanyId = company.Id,
            VendorCode = key,
            Name = "Test vendor",
            IsActive = true
        };

        db.Users.Add(user);
        db.ConstructionSites.Add(site);
        db.Materials.Add(material);
        db.Vendors.Add(vendor);

        await db.SaveChangesAsync();

        return new Fixture(
            company.Id,
            user.Id,
            site.Id,
            material.Id,
            vendor.Id);
    }

    private static PurchaseOrderService Orders(
        ApplicationDbContext db)
        => new(
            db,
            new PermissionEvaluator(db),
            new DocumentNumberGenerator(db));

    private static GoodsReceiptService Receipts(
        ApplicationDbContext db)
        => new(
            db,
            new NotificationPublisher(db),
            new DocumentNumberGenerator(db),
            new PermissionEvaluator(db));

    private static StockTransferService Transfers(
        ApplicationDbContext db)
        => new(
            db,
            new DocumentNumberGenerator(db),
            new PermissionEvaluator(db));

    private static StockAdjustmentService Adjustments(
        ApplicationDbContext db)
        => new(
            db,
            new DocumentNumberGenerator(db),
            new PermissionEvaluator(db));

    private static StockReturnService Returns(
        ApplicationDbContext db)
        => new(
            db,
            new DocumentNumberGenerator(db),
            new PermissionEvaluator(db));

    private static InvoiceService Invoices(
        ApplicationDbContext db)
        => new(
            db,
            new AuditService(db),
            new DocumentNumberGenerator(db),
            new PurchaseOrderPaymentReminderService(
                db, new NotificationPublisher(db)));

    private static PaymentService Payments(
        ApplicationDbContext db)
        => new(
            db,
            new PurchaseOrderPaymentReminderService(
                db, new NotificationPublisher(db)),
            new DocumentNumberGenerator(db),
            new AuditService(db),
            new PermissionEvaluator(db));

    private static CreatePurchaseOrderRequest OrderRequest(
        Fixture f,
        Guid? siteId = null)
        => new()
        {
            CompanyId = f.CompanyId,
            ConstructionSiteId = siteId,
            VendorId = f.VendorId,
            OrderDate = Today,
            CurrencyCode = "ETB",
            ExchangeRate = 1m,
            Lines =
            [
                new PurchaseOrderLineRequest
                {
                    MaterialId = f.MaterialId,
                    OrderedQuantity = 10m,
                    UnitPrice = 20m,
                    TaxAmount = 0m
                }
            ]
        };

    private static async Task<Guid> ReadyOrderAsync(
        ApplicationDbContext db,
        Fixture f,
        Guid? siteId = null)
    {
        var service = Orders(db);

        var order = await service.CreateAsync(
            f.UserId, OrderRequest(f, siteId));

        await service.SubmitAsync(f.UserId, order.Id);
        await service.ApproveAsync(f.UserId, order.Id);
        await service.SendToVendorAsync(f.UserId, order.Id);

        return order.Id;
    }

    private static async Task<CreateGoodsReceiptRequest>
        ReceiptRequestAsync(
            ApplicationDbContext db,
            Guid orderId,
            Guid? siteId,
            decimal quantity)
    {
        var line = await db.PurchaseOrderLines
            .AsNoTracking()
            .SingleAsync(x => x.PurchaseOrderId == orderId);

        return new CreateGoodsReceiptRequest
        {
            ClientRequestId = Guid.NewGuid(),
            PurchaseOrderId = orderId,
            ConstructionSiteId = siteId,
            ReceivedAtUtc = DateTime.UtcNow,
            Lines =
            [
                new CreateGoodsReceiptLineRequest
                {
                    PurchaseOrderLineId = line.Id,
                    ReceivedQuantity = quantity,
                    AcceptedQuantity = quantity
                }
            ]
        };
    }

    private static async Task AssignSiteAsync(
        ApplicationDbContext db,
        Fixture f)
    {
        db.UserSiteAccesses.Add(new UserSiteAccess
        {
            UserId = f.UserId,
            CompanyId = f.CompanyId,
            SiteId = f.SiteId,
            IsDefault = true,
            IsActive = true
        });

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task SeedStockAsync(
        ApplicationDbContext db,
        Fixture f,
        Guid? siteId,
        decimal quantity,
        decimal cost)
    {
        db.StockItems.Add(new StockItem
        {
            CompanyId = f.CompanyId,
            ConstructionSiteId = siteId,
            MaterialId = f.MaterialId,
            QuantityOnHand = quantity,
            AverageUnitCost = cost
        });

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static Task<StockItem> StockAsync(
        ApplicationDbContext db,
        Fixture f,
        Guid? siteId)
        => db.StockItems.AsNoTracking().SingleAsync(
            x => x.CompanyId == f.CompanyId &&
                 x.MaterialId == f.MaterialId &&
                 x.ConstructionSiteId == siteId);

    private static CreateStockTransferRequest TransferRequest(
        Fixture f,
        bool fromCompany,
        decimal quantity)
        => new()
        {
            CompanyId = f.CompanyId,
            SourceCompanyScope = fromCompany,
            DestinationCompanyScope = !fromCompany,
            SourceConstructionSiteId =
                fromCompany ? null : f.SiteId,
            DestinationConstructionSiteId =
                fromCompany ? f.SiteId : null,
            MaterialId = f.MaterialId,
            Quantity = quantity,
            TransferDateUtc = DateTime.UtcNow
        };

    private static CreateInvoiceRequest InvoiceRequest(
        Fixture f,
        Guid orderId,
        Guid? siteId)
        => new(
            ConstructionSiteId: siteId,
            ProjectId: null,
            VendorId: f.VendorId,
            InvoiceNumber: "INV-" + Unique(),
            Type: InvoiceType.VendorBill,
            InvoiceDate: Today,
            DueDate: null,
            Subtotal: 200m,
            TaxAmount: 0m,
            TotalAmount: 200m,
            CurrencyCode: "ETB",
            ExchangeRate: 1m,
            Description: "Integration invoice",
            ExternalReference: null,
            CompanyId: f.CompanyId,
            PurchaseOrderId: orderId);

    private static CreatePaymentRequest PaymentRequest(
        Fixture f,
        Guid orderId,
        Guid? siteId,
        Guid? invoiceId = null)
        => new(
            ConstructionSiteId: siteId,
            ProjectId: null,
            InvoiceId: invoiceId,
            VendorId: f.VendorId,
            PayrollRecordId: null,
            PurchaseOrderId:
                invoiceId.HasValue ? null : orderId,
            PaymentNumber: "PAY-" + Unique(),
            PaymentDate: Today,
            Direction: PaymentDirection.Outgoing,
            Amount: 50m,
            CurrencyCode: "ETB",
            ExchangeRate: 1m,
            PaymentMethod: "Bank",
            ReferenceNumber: null,
            Notes: "Integration payment")
        {
            CompanyId = f.CompanyId
        };

    // Procurement

    [Fact]
    public async Task CompanyPurchaseOrderIsPersisted()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var response = await Orders(db).CreateAsync(
            f.UserId, OrderRequest(f));

        db.ChangeTracker.Clear();

        var saved = await db.PurchaseOrders
            .SingleAsync(x => x.Id == response.Id);

        Assert.Null(saved.ConstructionSiteId);
        Assert.Equal(f.CompanyId, saved.CompanyId);
        Assert.Equal(200m, saved.TotalAmount);
        Assert.Equal("ETB", saved.CurrencyCode);
        Assert.Equal(1m, saved.ExchangeRate);
    }

    [Fact]
    public async Task CompanyAndSiteOrdersRemainSeparate()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var company = await Orders(db).CreateAsync(
            f.UserId, OrderRequest(f));

        var site = await Orders(db).CreateAsync(
            f.UserId, OrderRequest(f, f.SiteId));

        db.ChangeTracker.Clear();

        Assert.Null((await db.PurchaseOrders
            .SingleAsync(x => x.Id == company.Id))
            .ConstructionSiteId);

        Assert.Equal((Guid?)f.SiteId,
            (await db.PurchaseOrders
                .SingleAsync(x => x.Id == site.Id))
                .ConstructionSiteId);
    }

    [Fact]
    public async Task CrossTenantPurchaseOrderDenied()
    {
        await using var db = OpenDatabase();

        var f = await SeedAsync(db);
        var other = await SeedAsync(db);

        var order = await Orders(db).CreateAsync(
            other.UserId, OrderRequest(other));

        await Assert.ThrowsAnyAsync<ManagementException>(
            () => Orders(db).GetByIdAsync(
                f.UserId, order.Id));
    }

    [Fact]
    public async Task AssignedUserCannotCreateCompanyOrder()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        await AssignSiteAsync(db, f);

        await Assert.ThrowsAnyAsync<ManagementException>(
            () => Orders(db).CreateAsync(
                f.UserId, OrderRequest(f)));
    }

    [Theory]
    [InlineData("USD", 1)]
    [InlineData("ETB", 2)]
    public async Task PurchaseOrderRejectsInvalidCurrency(
        string currency, int rate)
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var request = OrderRequest(f);
        request.CurrencyCode = currency;
        request.ExchangeRate = rate;

        await Assert.ThrowsAnyAsync<ManagementException>(
            () => Orders(db).CreateAsync(f.UserId, request));

        Assert.False(await db.PurchaseOrders.AnyAsync(
            x => x.CompanyId == f.CompanyId));
    }

    // Goods receipt

    [Fact]
    public async Task CompanyReceiptUpdatesCompanyStock()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var orderId = await ReadyOrderAsync(db, f);

        var request = await ReceiptRequestAsync(
            db, orderId, null, 10m);

        await Receipts(db).CreateAsync(f.UserId, request);

        db.ChangeTracker.Clear();

        var stock = await StockAsync(db, f, null);

        Assert.Equal(10m, stock.QuantityOnHand);
        Assert.Equal(20m, stock.AverageUnitCost);

        var order = await db.PurchaseOrders
            .SingleAsync(x => x.Id == orderId);

        Assert.Equal(PurchaseOrderStatus.Delivered,
            order.Status);

        Assert.False(await db.StockItems.AnyAsync(
            x => x.CompanyId == f.CompanyId &&
                 x.ConstructionSiteId.HasValue));
    }

    [Fact]
    public async Task GoodsReceiptRejectsScopeMismatch()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var orderId = await ReadyOrderAsync(db, f);

        var request = await ReceiptRequestAsync(
            db, orderId, f.SiteId, 5m);

        await Assert.ThrowsAnyAsync<ManagementException>(
            () => Receipts(db).CreateAsync(
                f.UserId, request));

        Assert.False(await db.GoodsReceipts.AnyAsync(
            x => x.PurchaseOrderId == orderId));
    }

    [Fact]
    public async Task GoodsReceiptRejectsExcessQuantity()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var orderId = await ReadyOrderAsync(db, f);

        var request = await ReceiptRequestAsync(
            db, orderId, null, 11m);

        await Assert.ThrowsAnyAsync<ManagementException>(
            () => Receipts(db).CreateAsync(
                f.UserId, request));

        db.ChangeTracker.Clear();

        Assert.False(await db.GoodsReceipts.AnyAsync(
            x => x.PurchaseOrderId == orderId));

        Assert.False(await db.StockItems.AnyAsync(
            x => x.CompanyId == f.CompanyId));
    }

    [Fact]
    public async Task ReceiptRetryDoesNotDuplicateStock()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var orderId = await ReadyOrderAsync(db, f);

        var request = await ReceiptRequestAsync(
            db, orderId, null, 5m);

        await Receipts(db).CreateAsync(f.UserId, request);

        db.ChangeTracker.Clear();

        await Receipts(db).CreateAsync(f.UserId, request);

        Assert.Equal(1, await db.GoodsReceipts.CountAsync(
            x => x.PurchaseOrderId == orderId));

        Assert.Equal(5m,
            (await StockAsync(db, f, null)).QuantityOnHand);
    }

    // Inventory and valuation

    [Fact]
    public async Task CompanyToSiteTransferConservesQuantity()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        await SeedStockAsync(db, f, null, 10m, 20m);
        await SeedStockAsync(db, f, f.SiteId, 5m, 10m);

        await Transfers(db).CreateAsync(
            f.UserId, TransferRequest(f, true, 5m));

        db.ChangeTracker.Clear();

        var source = await StockAsync(db, f, null);
        var target = await StockAsync(db, f, f.SiteId);

        Assert.Equal(5m, source.QuantityOnHand);
        Assert.Equal(10m, target.QuantityOnHand);
        Assert.Equal(15m, target.AverageUnitCost);

        Assert.Equal(15m,
            source.QuantityOnHand + target.QuantityOnHand);
    }

    [Fact]
    public async Task SiteToCompanyTransferConservesQuantity()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        await SeedStockAsync(db, f, f.SiteId, 10m, 30m);
        await SeedStockAsync(db, f, null, 5m, 10m);

        await Transfers(db).CreateAsync(
            f.UserId, TransferRequest(f, false, 5m));

        db.ChangeTracker.Clear();

        Assert.Equal(5m,
            (await StockAsync(db, f, f.SiteId)).QuantityOnHand);

        var target = await StockAsync(db, f, null);

        Assert.Equal(10m, target.QuantityOnHand);
        Assert.Equal(20m, target.AverageUnitCost);
    }

    [Fact]
    public async Task TransferCannotOverdrawStock()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        await SeedStockAsync(db, f, null, 5m, 20m);

        await Assert.ThrowsAnyAsync<ManagementException>(
            () => Transfers(db).CreateAsync(
                f.UserId, TransferRequest(f, true, 6m)));

        db.ChangeTracker.Clear();

        Assert.Equal(5m,
            (await StockAsync(db, f, null)).QuantityOnHand);
    }

    [Fact]
    public async Task AssignedUserCannotTransferCompanyStock()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        await SeedStockAsync(db, f, null, 10m, 20m);
        await AssignSiteAsync(db, f);

        await Assert.ThrowsAnyAsync<ManagementException>(
            () => Transfers(db).CreateAsync(
                f.UserId, TransferRequest(f, true, 5m)));
    }

    [Fact]
    public async Task TransferRequiresExplicitCompanyScope()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        await SeedStockAsync(db, f, null, 10m, 20m);

        var request = TransferRequest(f, true, 5m);
        request.SourceCompanyScope = false;

        await Assert.ThrowsAnyAsync<ManagementException>(
            () => Transfers(db).CreateAsync(
                f.UserId, request));
    }

    [Fact]
    public async Task CompanyAdjustmentUsesWeightedAverage()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        await SeedStockAsync(db, f, null, 10m, 20m);

        await Adjustments(db).CreateAsync(
            f.UserId,
            new CreateStockAdjustmentRequest
            {
                CompanyId = f.CompanyId,
                CompanyScope = true,
                MaterialId = f.MaterialId,
                Increase = true,
                Quantity = 10m,
                UnitCost = 40m,
                AdjustmentDateUtc = DateTime.UtcNow,
                Reason = "Integration adjustment"
            });

        db.ChangeTracker.Clear();

        var stock = await StockAsync(db, f, null);

        Assert.Equal(20m, stock.QuantityOnHand);
        Assert.Equal(30m, stock.AverageUnitCost);
    }

    [Fact]
    public async Task StockDecreaseCannotOverdraw()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        await SeedStockAsync(db, f, null, 5m, 20m);

        await Assert.ThrowsAnyAsync<ManagementException>(
            () => Adjustments(db).CreateAsync(
                f.UserId,
                new CreateStockAdjustmentRequest
                {
                    CompanyId = f.CompanyId,
                    CompanyScope = true,
                    MaterialId = f.MaterialId,
                    Increase = false,
                    Quantity = 6m,
                    AdjustmentDateUtc = DateTime.UtcNow,
                    Reason = "Excess adjustment"
                }));

        db.ChangeTracker.Clear();

        Assert.Equal(5m,
            (await StockAsync(db, f, null)).QuantityOnHand);
    }

    // Finance

    [Fact]
    public async Task CompanyInvoiceCanLinkCompanyOrder()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var orderId = await ReadyOrderAsync(db, f);

        var response = await Invoices(db).CreateAsync(
            f.UserId, InvoiceRequest(f, orderId, null));

        db.ChangeTracker.Clear();

        var invoice = await db.Invoices
            .SingleAsync(x => x.Id == response.Id);

        Assert.Null(invoice.ConstructionSiteId);
        Assert.Equal((Guid?)orderId, invoice.PurchaseOrderId);
        Assert.Equal(f.CompanyId, invoice.CompanyId);
    }

    [Fact]
    public async Task CompanyInvoiceCannotLinkSiteOrder()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var orderId = await ReadyOrderAsync(db, f, f.SiteId);

        await Assert.ThrowsAnyAsync<ManagementException>(
            () => Invoices(db).CreateAsync(
                f.UserId, InvoiceRequest(f, orderId, null)));
    }

    [Fact]
    public async Task CompanyPaymentCannotLinkSiteOrder()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var orderId = await ReadyOrderAsync(db, f, f.SiteId);

        await Assert.ThrowsAnyAsync<ManagementException>(
            () => Payments(db).CreateAsync(
                f.UserId, PaymentRequest(f, orderId, null)));
    }

    [Fact]
    public async Task CompanyPaymentCanSettleCompanyOrder()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var orderId = await ReadyOrderAsync(db, f);

        var payment = await Payments(db).CreateAsync(
            f.UserId, PaymentRequest(f, orderId, null));

        await Payments(db).CompletePaymentAsync(
            f.UserId, payment.Id);

        db.ChangeTracker.Clear();

        var saved = await db.Payments.SingleAsync(
            x => x.Id == payment.Id);

        Assert.Equal(PaymentStatus.Completed, saved.Status);
        Assert.Null(saved.ConstructionSiteId);
        Assert.Equal((Guid?)orderId, saved.PurchaseOrderId);
        Assert.Equal(50m, saved.Amount);
    }

    [Theory]
    [InlineData("USD", 1)]
    [InlineData("ETB", 2)]
    public async Task PaymentRejectsInvalidCurrency(
        string currency, int rate)
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var orderId = await ReadyOrderAsync(db, f);

        var request = PaymentRequest(f, orderId, null)
            with
            {
                CurrencyCode = currency,
                ExchangeRate = rate
            };

        await Assert.ThrowsAnyAsync<ManagementException>(
            () => Payments(db).CreateAsync(
                f.UserId, request));
    }

    [Theory]
    [InlineData("USD", 1)]
    [InlineData("ETB", 2)]
    public async Task InvoiceRejectsInvalidCurrency(
        string currency, int rate)
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var orderId = await ReadyOrderAsync(db, f);

        var request = InvoiceRequest(f, orderId, null)
            with
            {
                CurrencyCode = currency,
                ExchangeRate = rate
            };

        await Assert.ThrowsAnyAsync<ManagementException>(
            () => Invoices(db).CreateAsync(
                f.UserId, request));
    }

    // Reporting

    [Fact]
    public async Task FinancialSummaryExecutesOnPostgreSql()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var service = new FinancialSummaryService(
            db, new PermissionEvaluator(db));

        Assert.NotNull(await service.GetCompanySummaryAsync(
            f.UserId));

        Assert.NotNull(await service.GetSiteSummaryAsync(
            f.UserId, f.SiteId));
    }

    [Fact]
    public async Task ReportingQueriesExecuteOnPostgreSql()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var service = new ReportingService(db);

        Assert.NotNull(await service.GetFinancialSummaryAsync(
            f.UserId));

        Assert.NotNull(await service.GetExecutiveDashboardAsync(
            f.UserId));

        Assert.NotNull(
            await service.GetSiteFinancialSummaryAsync(
                f.UserId, f.SiteId));

        Assert.NotNull(
            await service.GetManagementReportsAsync(
                f.UserId, null));
    }

    [Fact]
    public async Task HistoricalInvalidCurrencyFailsClosed()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var budget = new Budget
        {
            CompanyId = f.CompanyId,
            ConstructionSiteId = f.SiteId,
            BudgetNumber = "B-" + Unique(),
            Name = "Historical invalid currency",
            CurrencyCode = "USD",
            TotalAmount = 100m,
            Status = BudgetStatus.Approved
        };

        db.Budgets.Add(budget);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var summary = new FinancialSummaryService(
            db, new PermissionEvaluator(db));

        await Assert.ThrowsAsync<
            FinancialCurrencyIntegrityException>(
                () => summary.GetCompanySummaryAsync(
                    f.UserId));

        await Assert.ThrowsAsync<
            FinancialCurrencyIntegrityException>(
                () => summary.GetSiteSummaryAsync(
                    f.UserId, f.SiteId));

        await Assert.ThrowsAsync<
            FinancialCurrencyIntegrityException>(
                () => new ReportingService(db)
                    .GetSiteFinancialSummaryAsync(
                        f.UserId, f.SiteId));
    }

    [Fact]
    public async Task FinancialPermissionIsRequired()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var role = new Role
        {
            Name = "Restricted-" + Unique(),
            NormalizedName = "RESTRICTED-" + Unique()
        };

        role.GranularPermissions.Add(
            new RoleGranularPermission
            {
                Permission = GranularPermission.Reports_View
            });

        var user = await db.Users
            .Include(x => x.UserRoles)
            .SingleAsync(x => x.Id == f.UserId);

        foreach (var assignment in user.UserRoles)
            assignment.IsDeleted = true;

        db.Roles.Add(role);

        db.UserRoles.Add(new UserRole
        {
            UserId = user.Id,
            User = user,
            RoleId = role.Id,
            Role = role
        });

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var summary = new FinancialSummaryService(
            db, new PermissionEvaluator(db));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => summary.GetCompanySummaryAsync(f.UserId));

        await Assert.ThrowsAnyAsync<ManagementException>(
            () => new ReportingService(db)
                .GetFinancialSummaryAsync(f.UserId));
    }

    // Database constraints

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DuplicateStockScopeIsRejected(
        bool companyScope)
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        Guid? siteId = companyScope ? null : f.SiteId;

        await SeedStockAsync(db, f, siteId, 5m, 20m);

        db.StockItems.Add(new StockItem
        {
            CompanyId = f.CompanyId,
            ConstructionSiteId = siteId,
            MaterialId = f.MaterialId,
            QuantityOnHand = 1m,
            AverageUnitCost = 20m
        });

        var error = await Assert.ThrowsAsync<DbUpdateException>(
            () => db.SaveChangesAsync());

        var pg = Assert.IsType<PostgresException>(
            error.InnerException);

        Assert.Equal(
            PostgresErrorCodes.UniqueViolation,
            pg.SqlState);
    }

    [Fact]
    public async Task CompanyAndSiteStockCanCoexist()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        await SeedStockAsync(db, f, null, 5m, 20m);
        await SeedStockAsync(db, f, f.SiteId, 8m, 20m);

        Assert.Equal(2, await db.StockItems.CountAsync(
            x => x.CompanyId == f.CompanyId &&
                 x.MaterialId == f.MaterialId));
    }

    [Fact]
    public async Task StockRejectsMissingMaterialForeignKey()
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        db.StockItems.Add(new StockItem
        {
            CompanyId = f.CompanyId,
            ConstructionSiteId = null,
            MaterialId = Guid.NewGuid(),
            QuantityOnHand = 1m,
            AverageUnitCost = 20m
        });

        var error = await Assert.ThrowsAsync<DbUpdateException>(
            () => db.SaveChangesAsync());

        var pg = Assert.IsType<PostgresException>(
            error.InnerException);

        Assert.Equal(
            PostgresErrorCodes.ForeignKeyViolation,
            pg.SqlState);
    }

    // Service entry point security

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InactiveOrDeletedUserCannotCreateOrder(
        bool deleted)
    {
        await using var db = OpenDatabase();
        var f = await SeedAsync(db);

        var user = await db.Users.SingleAsync(
            x => x.Id == f.UserId);

        if (deleted)
            user.IsDeleted = true;
        else
            user.IsActive = false;

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await Assert.ThrowsAnyAsync<ManagementException>(
            () => Orders(db).CreateAsync(
                f.UserId, OrderRequest(f)));
    }
}

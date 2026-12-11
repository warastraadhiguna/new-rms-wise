using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Pos.NodeService.Auth;
using Pos.NodeService.Catalog;
using Pos.NodeService.Customers;
using Pos.NodeService.Devices;
using Pos.NodeService.Sales;
using Pos.NodeService.Shifts;
using Pos.NodeService.Nodes;
using Pos.NodeService.Stock;
using Pos.NodeService.Sync;
using Pos.Shared.Time;
using Pos.Shared.Auth;

namespace Pos.NodeService.Api;

public static class ApiEndpoints
{
    public static IEndpointRouteBuilder MapApiV1(this IEndpointRouteBuilder app)
    {
        // Device activation (Tugas 18b): the only calls without a device credential (the PC has none yet).
        var activation = app.MapGroup("/api/v1/device-activations").AddEndpointFilter<ApiExceptionFilter>();
        activation.MapPost("", (DeviceActivationRequest request, DeviceActivationService service, CancellationToken ct) =>
            service.RequestAsync(request, ct));
        activation.MapPost("/{id:guid}/check", (Guid id, DeviceActivationCheckRequest request, DeviceActivationService service, CancellationToken ct) =>
            service.CheckAsync(id, request, ct));

        // Everything else needs an activated device (X-Device-Credential) — login included.
        var api = app.MapGroup("/api/v1").AddEndpointFilter<ApiExceptionFilter>().AddEndpointFilter<DeviceFilter>();

        // Perangkat (store admin): this node's activation requests and HQ's decisions.
        api.MapGet("/device-activations", (DeviceActivationService service, CancellationToken ct) => service.ListAsync(ct))
            .RequireAuthorization(Permissions.DeviceView);

        var auth = api.MapGroup("/auth");
        auth.MapPost("/login", (LoginRequest request, AuthService service, CancellationToken ct) =>
            service.LoginWithPasswordAsync(request, ct));
        auth.MapPost("/pin", (PinLoginRequest request, AuthService service, CancellationToken ct) =>
            service.LoginWithPinAsync(request, ct));
        // A supervisor approves one action for the logged-in user (one-time token, valid briefly).
        auth.MapPost("/approve", (ApproveRequest request, AuthService service, ClaimsPrincipal user, CancellationToken ct) =>
                service.ApproveAsync(request, user.UserId(), ct))
            .RequireAuthorization();

        // The user comes from the token and the device from its credential, never from the request body.
        var shifts = api.MapGroup("/shifts");
        shifts.MapGet("/current", (ShiftService service, HttpContext http, CancellationToken ct) =>
                service.GetCurrentAsync(DeviceFilter.DeviceId(http), ct))
            .RequireAuthorization();
        shifts.MapPost("/open", async (OpenShiftRequest request, ShiftService service, HttpContext http, ClaimsPrincipal user, CancellationToken ct) =>
            {
                var shift = await service.OpenAsync(request, DeviceFilter.DeviceId(http), user.UserId(), ct);
                return Results.Created($"/api/v1/shifts/{shift.Id}", shift);
            })
            .AddEndpointFilter<NodeInitializedFilter>()
            .RequireAuthorization(Permissions.ShiftOpen);
        // Tutup Shift: the cashier of the shift, or a user with shift.close (then notes are required).
        shifts.MapGet("/{shiftId:guid}/closing", (Guid shiftId, ShiftService service, ClaimsPrincipal user, CancellationToken ct) =>
                service.GetClosingAsync(shiftId, user.UserId(), user.HasPermission(Permissions.ShiftClose), ct))
            .RequireAuthorization();
        shifts.MapPost("/close", async (CloseShiftRequest request, ShiftService service, ClaimsPrincipal user, CancellationToken ct) =>
                Results.Ok(await service.CloseAsync(request, user.UserId(), user.HasPermission(Permissions.ShiftClose), ct)))
            .RequireAuthorization();

        // 201 when created, 200 when the same sale id was already stored (idempotent retry from the client).
        api.MapPost("/sales", async (CreateSaleRequest request, SaleService service, HttpContext http, ClaimsPrincipal user, CancellationToken ct) =>
            {
                var permissions = PermissionSet.FromNames(user.FindAll(TokenService.PermissionClaim).Select(c => c.Value));
                var result = await service.CreateAsync(request, DeviceFilter.DeviceId(http), user.UserId(), permissions, ct);
                return result.Replayed ? Results.Ok(result) : Results.Created($"/api/v1/sales/{result.Sale.Id}", result);
            })
            .AddEndpointFilter<NodeInitializedFilter>()
            .RequireAuthorization(Permissions.SaleCreate);

        // F12 "Batal": a cancelled cart with its reason (201 created, 200 when the id was already stored).
        api.MapPost("/cart-cancellations", async (CartCancellationRequest request, CartCancellationService service, HttpContext http, ClaimsPrincipal user, CancellationToken ct) =>
            {
                var permissions = PermissionSet.FromNames(user.FindAll(TokenService.PermissionClaim).Select(c => c.Value));
                var result = await service.CreateAsync(request, DeviceFilter.DeviceId(http), user.UserId(), permissions, ct);
                return result.Replayed
                    ? Results.Ok(result.Cancellation)
                    : Results.Created($"/api/v1/cart-cancellations/{result.Cancellation.Id}", result.Cancellation);
            })
            .AddEndpointFilter<NodeInitializedFilter>()
            .RequireAuthorization(Permissions.SaleCreate);

        // Payment dialog: methods, cash rounding, currency precision, the user's discount limit.
        api.MapGet("/sales/config", (SalesConfigService service, ClaimsPrincipal user, CancellationToken ct) =>
                service.GetAsync(PermissionSet.FromNames(user.FindAll(TokenService.PermissionClaim).Select(c => c.Value)), ct))
            .RequireAuthorization(Permissions.SaleCreate);

        // Data Penjualan: branch dates from..to (default today), q = nota / member / cashier. Without sale.history only H-N days.
        api.MapGet("/sales", (DateOnly? from, DateOnly? to, string? q, int? offset, int? limit, SalesListService service,
                NodeIdentity nodeIdentity, TimeProvider clock, ClaimsPrincipal user, CancellationToken ct) =>
                ListSalesAsync(from, to, q, offset, limit, service, nodeIdentity, clock, user, ct))
            .RequireAuthorization(Policies.SalesRead);

        // Void (10b): only while the sale's shift is open; reason + notes; sale.void or a supervisor's approval.
        api.MapPost("/sales/{saleId:guid}/void", async (Guid saleId, VoidSaleRequest request, SaleVoidService service,
                ClaimsPrincipal user, CancellationToken ct) =>
            {
                var result = await service.VoidAsync(saleId, request, user.UserId(), user.HasPermission(Permissions.SaleVoid), ct);
                return result.Replayed ? Results.Ok(result.Void) : Results.Created($"/api/v1/sales/{saleId}/void", result.Void);
            })
            .AddEndpointFilter<NodeInitializedFilter>()
            .RequireAuthorization(Policies.SalesRead);
        api.MapGet("/reasons", (string type, SaleVoidService service, CancellationToken ct) => service.ReasonsAsync(type, ct))
            .RequireAuthorization(Policies.SalesRead);

        // Retur penjualan (10c): the nota to return (by id or number), create (device header: a refund needs its open shift),
        // Data Retur Penjualan and the detail.
        var returns = api.MapGroup("/returns");
        returns.MapGet("/source", ([FromQuery(Name = "sale_id")] Guid? saleId, string? number, SaleReturnService service, CancellationToken ct) =>
                service.GetSourceAsync(saleId, number, ct))
            .RequireAuthorization(Policies.SalesRead);
        returns.MapPost("", async (CreateSaleReturnRequest request, SaleReturnService service, HttpContext http, ClaimsPrincipal user,
                CancellationToken ct) =>
            {
                var result = await service.CreateAsync(request, DeviceFilter.DeviceId(http), user.UserId(),
                    user.HasPermission(Permissions.SaleReturnLate), ct);
                return result.Replayed ? Results.Ok(result.Return) : Results.Created($"/api/v1/returns/{result.Return.Id}", result.Return);
            })
            .AddEndpointFilter<NodeInitializedFilter>()
            .RequireAuthorization(Permissions.SaleCreate);
        returns.MapGet("", async (DateOnly? from, DateOnly? to, SaleReturnService service, NodeIdentity nodeIdentity, TimeProvider clock,
                CancellationToken ct) =>
            {
                var today = BranchClock.Today(clock.GetUtcNow().UtcDateTime, (await nodeIdentity.GetAsync(ct)).TimeZone);
                return await service.ListAsync(from ?? today, to ?? today, ct);
            })
            .RequireAuthorization(Policies.SalesRead);
        returns.MapGet("/{returnId:guid}", (Guid returnId, SaleReturnService service, CancellationToken ct) => service.GetAsync(returnId, ct))
            .RequireAuthorization(Policies.SalesRead);

        // Receipt data of a stored sale (print after payment, F5 reprint): names, cashier, branch timezone, receipt texts.
        api.MapGet("/sales/{saleId:guid}", (Guid saleId, SaleDetailService service, CancellationToken ct) => service.GetAsync(saleId, ct))
            .RequireAuthorization(Policies.SalesRead);

        // Product lookup is shared by the cashier, the stock screens and Form Mutasi Lokasi.
        api.MapGet("/products/search", (string? q, ProductSearchService service, CancellationToken ct) => service.SearchAsync(q, ct))
            .RequireAuthorization(Policies.ProductLookup);
        api.MapGet("/products/{productId:guid}/units", (Guid productId, ProductSearchService service, CancellationToken ct) =>
                service.GetUnitsAsync(productId, ct))
            .RequireAuthorization(Policies.ProductLookup);
        api.MapGet("/customers/search", (string? q, CustomerSearchService service, CancellationToken ct) => service.SearchAsync(q, ct))
            .RequireAuthorization(Permissions.SaleCreate);

        // Store/warehouse admin screens (read-only). No purchase prices or cost at a node: HPP is computed at HQ.
        api.MapGet("/stock/locations", (StockQueryService service, CancellationToken ct) => service.GetLocationsAsync(ct))
            .RequireAuthorization(Policies.StockTransferRead);
        var stock = api.MapGroup("/stock").RequireAuthorization(Permissions.StockView);
        stock.MapGet("/totals", (string? q, [FromQuery(Name = "location_id")] Guid? locationId, int? offset, int? limit,
                [FromQuery(Name = "include_empty")] bool? includeEmpty,
                StockQueryService service, CancellationToken ct) =>
            service.GetTotalsAsync(q, locationId, offset ?? 0, limit ?? 200, ct, includeEmpty ?? false));
        stock.MapGet("/products/{productId:guid}/expiry", (Guid productId, [FromQuery(Name = "location_id")] Guid? locationId,
                StockQueryService service, CancellationToken ct) =>
            service.GetExpiryAsync(productId, locationId, ct));
        // Kartu Stok: paged ledger rows with running balance; from/to are branch dates (default: this month).
        stock.MapGet("/card", async ([FromQuery(Name = "product_id")] Guid productId, [FromQuery(Name = "location_id")] Guid? locationId,
                DateOnly? from, DateOnly? to, int? offset, int? limit, StockCardService service, NodeIdentity nodeIdentity,
                TimeProvider clock, CancellationToken ct) =>
            {
                var today = BranchClock.Today(clock.GetUtcNow().UtcDateTime, (await nodeIdentity.GetAsync(ct)).TimeZone);
                return await service.GetAsync(productId, locationId, from ?? new DateOnly(today.Year, today.Month, 1), to ?? today,
                    offset ?? 0, limit ?? 500, ct);
            });

        // Form Mutasi Lokasi (stock.transfer): 201 created, 200 when the same id was already stored (client retry).
        var transfers = api.MapGroup("/stock/transfers");
        transfers.MapPost("", async (CreateLocationTransferRequest request, LocationTransferService service, ClaimsPrincipal user,
                CancellationToken ct) =>
            {
                var result = await service.CreateAsync(request, user.UserId(), ct);
                return result.Replayed
                    ? Results.Ok(result.Transfer)
                    : Results.Created($"/api/v1/stock/transfers/{result.Transfer.Id}", result.Transfer);
            })
            .AddEndpointFilter<NodeInitializedFilter>()
            .RequireAuthorization(Permissions.StockTransfer);
        transfers.MapPost("/preview", (LocationTransferPreviewRequest request, LocationTransferService service, CancellationToken ct) =>
                service.PreviewAsync(request, ct))
            .RequireAuthorization(Permissions.StockTransfer);
        // Daftar Mutasi Lokasi and the detail (also from the Kartu Stok): branch dates, default this month.
        transfers.MapGet("", async (DateOnly? from, DateOnly? to, LocationTransferService service, NodeIdentity nodeIdentity,
                TimeProvider clock, CancellationToken ct) =>
            {
                var today = BranchClock.Today(clock.GetUtcNow().UtcDateTime, (await nodeIdentity.GetAsync(ct)).TimeZone);
                return await service.ListAsync(from ?? new DateOnly(today.Year, today.Month, 1), to ?? today, ct);
            })
            .RequireAuthorization(Policies.StockTransferRead);
        transfers.MapGet("/{transferId:guid}", (Guid transferId, LocationTransferService service, CancellationToken ct) =>
                service.GetAsync(transferId, ct))
            .RequireAuthorization(Policies.StockTransferRead);

        // Terima Barang (goods.receive): open POs of this node from HQ, receive against one; list and detail.
        var orders = api.MapGroup("/purchase-orders").RequireAuthorization(Permissions.GoodsReceive);
        orders.MapGet("/open", (string? q, GoodsReceiptService service, CancellationToken ct) => service.OpenOrdersAsync(q, ct));
        orders.MapGet("/{orderId:guid}", (Guid orderId, GoodsReceiptService service, CancellationToken ct) => service.GetOrderAsync(orderId, ct));
        var receipts = api.MapGroup("/goods-receipts").RequireAuthorization(Permissions.GoodsReceive);
        receipts.MapPost("", async (CreateGoodsReceiptRequest request, GoodsReceiptService service, ClaimsPrincipal user, CancellationToken ct) =>
            {
                var result = await service.CreateAsync(request, user.UserId(), ct);
                return result.Replayed ? Results.Ok(result) : Results.Created($"/api/v1/goods-receipts/{result.Receipt.Id}", result);
            })
            .AddEndpointFilter<NodeInitializedFilter>();
        receipts.MapGet("", async (DateOnly? from, DateOnly? to, string? q, GoodsReceiptService service, NodeIdentity nodeIdentity,
                TimeProvider clock, CancellationToken ct) =>
            {
                var today = BranchClock.Today(clock.GetUtcNow().UtcDateTime, (await nodeIdentity.GetAsync(ct)).TimeZone);
                return await service.ListAsync(from ?? new DateOnly(today.Year, today.Month, 1), to ?? today, q, ct);
            });
        receipts.MapGet("/{receiptId:guid}", (Guid receiptId, GoodsReceiptService service, CancellationToken ct) =>
            service.GetAsync(receiptId, ct));

        // Stok Opname (stock.count): sessions, counting from several PCs, "anggap 0", submit, Lembar Hitung.
        var counts = api.MapGroup("/stock-counts").RequireAuthorization(Permissions.StockCount);
        counts.MapGet("/options", (StockCountService service, CancellationToken ct) => service.OptionsAsync(ct));
        counts.MapGet("", (string? status, StockCountService service, CancellationToken ct) => service.ListAsync(status, ct));
        counts.MapPost("", (CreateStockCountRequest request, StockCountService service, ClaimsPrincipal user, CancellationToken ct) =>
                service.CreateAsync(request, user.UserId(), ct))
            .AddEndpointFilter<NodeInitializedFilter>();
        counts.MapGet("/{countId:guid}", (Guid countId, StockCountService service, CancellationToken ct) => service.GetAsync(countId, ct));
        counts.MapPost("/{countId:guid}/lines", (Guid countId, CountLineRequest request, StockCountService service, ClaimsPrincipal user,
            CancellationToken ct) => service.CountAsync(countId, request, user.UserId(), ct));
        counts.MapGet("/{countId:guid}/uncounted", (Guid countId, StockCountService service, CancellationToken ct) =>
            service.UncountedAsync(countId, ct));
        counts.MapPost("/{countId:guid}/zero", (Guid countId, ZeroProductsRequest request, StockCountService service, ClaimsPrincipal user,
            CancellationToken ct) => service.ZeroAsync(countId, request, user.UserId(), ct));
        counts.MapPost("/{countId:guid}/submit", (Guid countId, StockCountService service, ClaimsPrincipal user, CancellationToken ct) =>
                service.SubmitAsync(countId, user.UserId(), ct))
            .AddEndpointFilter<NodeInitializedFilter>();
        counts.MapGet("/{countId:guid}/sheet", (Guid countId, StockCountService service, CancellationToken ct) => service.SheetAsync(countId, ct));

        // Penyesuaian Stok (stock.adjust): manual adjustments; above the limit stock.adjust.approve or a supervisor token.
        var adjustments = api.MapGroup("/stock-adjustments").RequireAuthorization(Permissions.StockAdjust);
        adjustments.MapGet("/options", (StockAdjustmentService service, CancellationToken ct) => service.OptionsAsync(ct));
        adjustments.MapPost("", async (CreateStockAdjustmentRequest request, StockAdjustmentService service, ClaimsPrincipal user, CancellationToken ct) =>
                Results.Ok(await service.CreateAsync(request, user.UserId(), user.HasPermission(Permissions.StockAdjustApprove), ct)))
            .AddEndpointFilter<NodeInitializedFilter>();
        adjustments.MapGet("", async (DateOnly? from, DateOnly? to, StockAdjustmentService service, NodeIdentity nodeIdentity, TimeProvider clock,
                CancellationToken ct) =>
            {
                var today = BranchClock.Today(clock.GetUtcNow().UtcDateTime, (await nodeIdentity.GetAsync(ct)).TimeZone);
                return await service.ListAsync(from ?? new DateOnly(today.Year, today.Month, 1), to ?? today, ct);
            });
        adjustments.MapGet("/{adjustmentId:guid}", (Guid adjustmentId, StockAdjustmentService service, CancellationToken ct) =>
            service.GetAsync(adjustmentId, ct));

        // Stock integrity (admin). The nightly check never repairs; a person reviews and then rebuilds.
        var stockAdmin = api.MapGroup("/admin/stock").RequireAuthorization(Permissions.StockRebuild);
        stockAdmin.MapPost("/integrity-check", (StockIntegrityService service, CancellationToken ct) => service.CheckAsync(ct));
        stockAdmin.MapPost("/rebuild-balances", (StockIntegrityService service, ClaimsPrincipal user, CancellationToken ct) =>
            service.RebuildAsync(user.UserId(), user.FindFirstValue(TokenService.NameClaim), ct));

        // Status bar of the desktop: "Sinkron: 2 menit lalu · 0 tertunda", red after sync.alert_minutes without success.
        api.MapGet("/sync/status", (SyncStatusService service, CancellationToken ct) => service.GetAsync(ct))
            .RequireAuthorization();

        // Dokumen Gagal Sinkron (admin): what HQ refused, and "Kirim ulang".
        var outbox = api.MapGroup("/sync/outbox").RequireAuthorization(Permissions.SyncManage);
        outbox.MapGet("/failed", (OutboxAdminService service, CancellationToken ct) => service.ListAsync(ct));
        outbox.MapPost("/{outboxId:long}/resend", (long outboxId, OutboxAdminService service, CancellationToken ct) =>
            service.ResendAsync(outboxId, ct));

        return app;
    }

    private static async Task<SalesListPage> ListSalesAsync(DateOnly? from, DateOnly? to, string? q, int? offset, int? limit,
        SalesListService service, NodeIdentity nodeIdentity, TimeProvider clock, ClaimsPrincipal user, CancellationToken ct)
    {
        var today = BranchClock.Today(clock.GetUtcNow().UtcDateTime, (await nodeIdentity.GetAsync(ct)).TimeZone);
        return await service.ListAsync(from ?? today, to ?? today, q, offset ?? 0, limit ?? 500,
            user.HasPermission(Permissions.SaleHistory), ct);
    }
}

namespace Pos.Desktop.Services;

public sealed record UserInfo(Guid Id, string Username, string FullName);

public sealed record NodeSummary(Guid Id, string Code, string Name);

/// <summary>Response of /auth/login and /auth/pin (snake_case JSON).</summary>
public sealed record LoginResult(
    string AccessToken,
    DateTime ExpiresAt,
    UserInfo User,
    IReadOnlyList<string> Permissions,
    NodeSummary Node);

public sealed record ShiftInfo(
    Guid Id,
    string Number,
    Guid CashierId,
    string Status,
    DateTime OpenedAt,
    decimal OpeningCash,
    string? CashierName = null);

public sealed record PriceTierInfo(decimal MinQty, decimal Price);

/// <summary>A product unit from /products/search or /products/{id}/units.</summary>
public sealed record ProductItem(
    Guid ProductId,
    Guid ProductUnitId,
    string Sku,
    string Name,
    string? Barcode,
    string UnitCode,
    string UnitName,
    decimal Conversion,
    bool AllowDecimal,
    bool AllowQtyMultiplier,
    bool TrackExpiry,
    string? Brand,
    string? Category,
    string? ShelfLocation,
    decimal? Price,
    decimal? DiscountPrice,
    IReadOnlyList<PriceTierInfo> PriceTiers,
    decimal StockBaseQty,
    decimal StockQty,
    string MatchedBy,
    string BaseUnitCode,
    bool BaseAllowDecimal)
{
    public bool IsExactMatch => MatchedBy is "barcode" or "sku";

    /// <summary>"Stok" column: plain number in the base unit, "1 BOX 14 PCS" in a larger unit.</summary>
    public string StockText => Pos.Shared.Units.StockDisplay.Format(
        StockBaseQty, UnitCode, Conversion, string.IsNullOrEmpty(BaseUnitCode) ? UnitCode : BaseUnitCode, BaseAllowDecimal);

    public Pos.Shared.Sales.CartItem ToCartItem() => new(
        ProductId, ProductUnitId, Sku, Name, UnitCode, Conversion, AllowDecimal, AllowQtyMultiplier,
        PriceTiers.Select(t => new Pos.Shared.Sales.PriceTier(t.MinQty, t.Price)).ToList(), StockBaseQty);
}

public sealed record CustomerItem(
    Guid Id,
    string Code,
    string Name,
    string? Phone,
    decimal? CreditLimit,
    decimal CreditOutstanding,
    decimal? CreditRemaining,
    short? PaymentTermDays,
    int Points)
{
    public string Display => $"{Code} - {Name}";
}

public sealed record ApprovalResult(string ApprovalToken, string Action, DateTime ExpiresAt, UserInfo ApprovedBy);

public sealed record CartCancellationLine(Guid ProductUnitId, decimal Qty, decimal UnitPrice, decimal LineTotal);

public sealed record CartCancellationResult(Guid Id, string Number, string Reason, decimal TotalAmount);

public sealed record PaymentMethodInfo(Guid Id, string Code, string Name, bool IsCash, bool IsCredit);

/// <summary>From /sales/config: what the payment dialog needs to compute the same totals as the server.</summary>
/// <param name="DiscountMaxPercent">The cashier's discount limit without a supervisor; null = no limit.</param>
public sealed record SalesConfig(
    IReadOnlyList<PaymentMethodInfo> PaymentMethods,
    decimal CashRoundingStep,
    string CashRoundingMode,
    int CurrencyDecimals,
    decimal? DiscountMaxPercent);

public sealed record SaleLineRequest(Guid ProductUnitId, decimal Qty);

public sealed record SalePaymentRequest(string Method, decimal Amount, string? Reference);

/// <param name="Id">UUID v7 created here; the same id is sent again after a network failure.</param>
public sealed record CreateSaleRequest(
    Guid Id,
    Guid? CustomerId,
    IReadOnlyList<SaleLineRequest> Lines,
    IReadOnlyList<SalePaymentRequest> Payments,
    string? Notes,
    decimal? DiscountPct,
    decimal? DiscountAmount,
    string? SupervisorUsername,
    string? SupervisorPassword,
    Guid? ExchangeReturnId = null);

public sealed record SaleSummary(
    Guid Id, string Number, decimal Subtotal, decimal DiscountAmount, decimal RoundingAmount, decimal Total,
    decimal Change, decimal CreditAmount);

/// <summary>A warning about a saved sale (the sale is NOT blocked).</summary>
public sealed record SaleWarningInfo(
    string Code, string Message, decimal? CreditLimit = null, decimal? OutstandingAfter = null, decimal? ExceededBy = null)
{
    private static readonly System.Globalization.CultureInfo Indonesian = System.Globalization.CultureInfo.GetCultureInfo("id-ID");

    /// <summary>What the cashier reads (Indonesian).</summary>
    public string Text => Code switch
    {
        "credit_limit_exceeded" when CreditLimit is { } limit && OutstandingAfter is { } after && ExceededBy is { } over =>
            $"Piutang pelanggan menjadi Rp {after.ToString("#,0", Indonesian)}, melebihi limit Rp {limit.ToString("#,0", Indonesian)} " +
            $"(lebih Rp {over.ToString("#,0", Indonesian)}). Penjualan tetap tersimpan.",
        "credit_limit_exceeded" => "Kredit pelanggan melebihi limit. Penjualan tetap tersimpan.",
        _ => Message,
    };
}

public sealed record SaleResult(SaleSummary Sale, IReadOnlyList<SaleWarningInfo> Warnings, bool Replayed);

/// <summary>Node Service calls used by the cashier screens.</summary>

/// <summary>
/// "Tutup Shift" data from the Node Service. Before closing with blind count the figures are null (count first);
/// after closing every figure is frozen. Times are UTC; <see cref="TimeZone"/> is the branch's.
/// </summary>
public sealed record ShiftSummary(
    Guid Id,
    string Number,
    Guid CashierId,
    string CashierName,
    string Status,
    DateTime OpenedAt,
    DateTime? ClosedAt,
    Guid? ClosedById,
    string? ClosedByName,
    string TimeZone,
    bool BlindCount,
    decimal OpeningCash,
    decimal? CashSales,
    decimal? CreditDownPayments,
    decimal? ReceivableCash,
    decimal? CashExpenses,
    IReadOnlyList<Pos.Shared.Sales.ShiftMethodTotal>? NonCash,
    int? SaleCount,
    int? CancellationCount,
    decimal? ExpectedCash,
    decimal? CountedCash,
    decimal? Difference,
    string? Notes,
    ReceiptText? Receipt,
    decimal? CashRefunds = null)
{
    public bool IsClosed => Status == "CLOSED";

    /// <summary>The figures are known (always after closing; before closing only without blind count).</summary>
    public bool HasFigures => ExpectedCash is not null;

    public Pos.Shared.Sales.ShiftTotals? Totals => HasFigures
        ? new(OpeningCash, CashSales ?? 0m, CreditDownPayments ?? 0m, ReceivableCash ?? 0m, CashExpenses ?? 0m,
            NonCash ?? [], SaleCount ?? 0, CancellationCount ?? 0, CashRefunds ?? 0m)
        : null;
}

/// <param name="Notes">Required when closing another cashier's shift.</param>
public sealed record CloseShiftRequest(Guid ShiftId, decimal CountedCash, string? Notes);

/// <summary>One row of Data Penjualan. <c>SoldAt</c> is UTC; <c>Status</c> is a <see cref="Pos.Shared.Sales.SaleStatuses"/> code.</summary>
public sealed record SalesListRow(
    Guid Id,
    string Number,
    DateTime SoldAt,
    string? CustomerCode,
    string? CustomerName,
    string CashierName,
    string PaymentMethods,
    decimal Total,
    decimal? DiscountPct,
    decimal DiscountAmount,
    decimal GrandTotal,
    decimal CreditAmount,
    decimal Outstanding,
    string Status,
    DateOnly? DueDate,
    string? Notes,
    bool ShiftOpen);

/// <param name="EarliestDate">The first date this user may see (null = no limit).</param>
public sealed record SalesListPage(IReadOnlyList<SalesListRow> Items, int Total, string TimeZone, DateOnly? EarliestDate);

/// <summary>A reason from the master list (SALE_VOID, RETURN).</summary>
public sealed record ReasonItem(Guid Id, string Type, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Chosen in the reason dialog.</summary>
public sealed record ReasonChoice(Guid ReasonId, string ReasonName, string Notes);

/// <param name="Id">UUID v7 kept for retries of the same void.</param>
public sealed record VoidSaleRequest(Guid Id, Guid ReasonId, string Notes, string? ApprovalToken);

/// <summary>A stored void (UTC time).</summary>
public sealed record SaleVoidInfo(
    Guid Id, Guid SaleId, string SaleNumber, Guid ReasonId, string ReasonName, string Notes, DateTime VoidedAt,
    Guid CreatedBy, string CreatedByName, Guid? ApprovedBy, string? ApprovedByName);

/// <summary>A nota line for the return form.</summary>
public sealed record ReturnSourceLine(
    Guid SaleLineId, int LineNo, Guid ProductId, string Sku, string Name, string UnitCode, decimal SoldQty, decimal ReturnedQty,
    decimal ReturnableQty, decimal NetUnitPrice, decimal NetLineTotal, bool AllowDecimal);

/// <summary>A nota to return (GET /returns/source). <c>SoldAt</c> UTC.</summary>
public sealed record ReturnSource(
    Guid SaleId, string SaleNumber, DateTime SoldAt, string TimeZone, DateOnly SaleDate, string? CustomerCode, string? CustomerName,
    string CashierName, decimal Total, decimal CreditAmount, decimal Outstanding, bool Voided, int WindowDays, bool WithinWindow,
    int CurrencyDecimals, IReadOnlyList<ReturnSourceLine> Lines);

/// <param name="Condition">GOOD (BAIK) or DAMAGED (RUSAK).</param>
public sealed record SaleReturnLineRequest(Guid SaleLineId, decimal Qty, string Condition);

public sealed record CreateSaleReturnRequest(
    Guid Id, Guid SaleId, string Settlement, Guid ReasonId, string? Notes, IReadOnlyList<SaleReturnLineRequest> Lines, string? ApprovalToken);

public sealed record ReturnExpiry(DateOnly? ExpiryDate, decimal BaseQty);

public sealed record SaleReturnLine(
    int LineNo, Guid SaleLineId, Guid ProductId, string Sku, string Name, Guid ProductUnitId, string UnitCode, decimal Qty, decimal BaseQty,
    decimal UnitPrice, decimal LineTotal, string Condition, Guid LocationId, string LocationCode, IReadOnlyList<ReturnExpiry> Expiries);

/// <summary>A stored return (UTC time). <c>ExchangeSaleId</c>: the sale its value paid (TUKAR BARANG), null while unused.</summary>
public sealed record SaleReturnInfo(
    Guid Id, string Number, Guid SaleId, string SaleNumber, Guid? ShiftId, DateTime ReturnedAt, string TimeZone, string Settlement,
    decimal Total, decimal RefundAmount, Guid ReasonId, string ReasonName, string? Notes, Guid CreatedBy, string CreatedByName,
    Guid? ApprovedBy, string? ApprovedByName, string? CustomerCode, string? CustomerName, Guid? ExchangeSaleId, string? ExchangeSaleNumber,
    IReadOnlyList<SaleReturnLine> Lines, ReceiptText? Receipt)
{
    public bool IsUnusedExchange => Settlement == Pos.Shared.Sales.ReturnSettlements.Exchange && ExchangeSaleId is null;
}

/// <summary>One row of Data Retur Penjualan (UTC time).</summary>
public sealed record SaleReturnSummary(
    Guid Id, string Number, DateTime ReturnedAt, string SaleNumber, string? CustomerName, string CreatedByName, string Settlement,
    decimal Total, string? Notes, bool ExchangeUsed, string TimeZone);
/// <summary>GET /api/v1/sync/status: e.g. Text "Sinkron: 2 menit lalu · 0 tertunda", IsAlert = show it red.</summary>
public sealed record SyncStatusInfo(bool Configured, string State, DateTime? LastSuccessAt, int PendingOutbox, int FailedOutbox, string Text, bool IsAlert);

/// <summary>GET /api/v1/sync/outbox/failed. Status: failed (refused for good) | waiting (HQ asked to send later) | queued.</summary>
/// <summary>Sent by a PC without a credential (Aktivasi Perangkat); ClaimHash = SHA-256 of the claim the PC keeps.</summary>
public sealed record DeviceActivationRequest(
    Guid Id, string Name, string Type, string Fingerprint, string ClaimHash, string? MachineName, string? AppVersion);

/// <param name="Credential">Given once: the first check after HQ approved.</param>
public sealed record DeviceActivationStatus(
    Guid Id, string Name, string Type, string Status, string StatusText, Guid? DeviceId, string? Notes, string? Credential,
    bool CredentialIssued, DateTime RequestedAt);

/// <summary>One row of Admin → Perangkat (device.view).</summary>
public sealed record DeviceActivationItem(
    Guid Id, string Name, string Type, string TypeText, string? MachineName, string? AppVersion, DateTime RequestedAt, string Status,
    string StatusText, Guid? DeviceId, string? Notes, bool CredentialIssued, string TimeZone);

public sealed record FailedOutboxItem(
    long OutboxId, string DocType, Guid DocId, int RowVersion, string? Number, DateTime CreatedAt, int Attempts,
    string? LastError, string Status, DateTime? FailedAt, DateTime? NextAttemptAt, string TimeZone);


// ---- Terima Barang (goods.receive) -------------------------------------------------------------

/// <summary>GET /api/v1/purchase-orders/open: a SENT PO of this node with something left to receive.</summary>
public sealed record OpenPurchaseOrder(
    Guid Id, string Number, string SupplierName, DateOnly OrderDate, DateOnly? ExpectedDate, int LineCount, int OpenLineCount);

/// <summary>A PO line with what this node received so far (PO unit) and the product's barcodes for scanning.</summary>
public sealed record PurchaseOrderLineForReceipt(
    Guid Id, int LineNo, Guid ProductId, string Sku, string Name, Guid ProductUnitId, string UnitCode, decimal Qty, decimal Conversion,
    decimal ReceivedQty, decimal RemainingQty, bool TrackExpiry, bool AllowDecimal, IReadOnlyList<string> Barcodes);

public sealed record ReceiptLocation(Guid Id, string Code, string Name, string Type)
{
    public string Display => $"{Code} - {Name}";
}

/// <summary>GET /api/v1/purchase-orders/{id}.</summary>
public sealed record PurchaseOrderForReceipt(
    Guid Id, string Number, string Status, Guid SupplierId, string SupplierName, DateOnly OrderDate, DateOnly? ExpectedDate, string? Notes,
    IReadOnlyList<PurchaseOrderLineForReceipt> Lines, IReadOnlyList<ReceiptLocation> Locations, Guid? DefaultLocationId,
    Guid? DamagedLocationId);

public sealed record GoodsReceiptLineRequest(Guid PurchaseOrderLineId, decimal GoodQty, decimal DamagedQty, DateOnly? ExpiryDate, Guid LocationId);

/// <param name="Id">UUID v7 made here; sent again after a failure it is stored once.</param>
public sealed record CreateGoodsReceiptRequest(
    Guid Id, Guid PurchaseOrderId, IReadOnlyList<GoodsReceiptLineRequest> Lines, string? SupplierDocNo = null, string? Notes = null);

public sealed record GoodsReceiptLine(
    int LineNo, Guid? PurchaseOrderLineId, Guid ProductId, string Sku, string Name, string UnitCode, decimal Qty, decimal DamagedQty,
    decimal BaseQty, decimal DamagedBaseQty, DateOnly? ExpiryDate, Guid LocationId, string LocationCode, string? DamagedLocationCode);

/// <summary>A stored goods receipt (UTC time) with the receipt texts for the "Bukti Terima Barang".</summary>
public sealed record GoodsReceiptInfo(
    Guid Id, Guid NodeId, string Number, Guid? PurchaseOrderId, string? PurchaseOrderNumber, string? SupplierName, string? SupplierDocNo,
    DateTime ReceivedAt, string TimeZone, string? Notes, Guid CreatedBy, string CreatedByName, IReadOnlyList<GoodsReceiptLine> Lines,
    ReceiptText? Receipt);

public sealed record GoodsReceiptResult(GoodsReceiptInfo Receipt, bool Replayed, IReadOnlyList<Pos.Shared.Purchasing.ReceiptWarning> Warnings);

public sealed record GoodsReceiptSummary(
    Guid Id, string Number, DateTime ReceivedAt, string? PurchaseOrderNumber, string? SupplierName, string? SupplierDocNo,
    string CreatedByName, int LineCount, decimal DamagedBaseQty, string TimeZone);

// ---- Penyesuaian Stok (stock.adjust) ------------------------------------------------------------------------

public sealed record AdjustmentOption(Guid Id, string Code, string Name)
{
    public string Display => Code.Length == 0 ? Name : $"{Code} - {Name}";
}

/// <param name="ApprovalLimit">A line above this absolute base qty needs a supervisor (0 = never).</param>
public sealed record StockAdjustmentOptions(IReadOnlyList<AdjustmentOption> Locations, IReadOnlyList<AdjustmentOption> Reasons, decimal ApprovalLimit);

public sealed record AdjustmentLineRequest(Guid ProductUnitId, decimal Qty, DateOnly? ExpiryDate);

public sealed record CreateStockAdjustmentRequest(
    Guid Id, Guid LocationId, Guid ReasonId, string? Notes, IReadOnlyList<AdjustmentLineRequest> Lines, string? ApprovalToken = null);

public sealed record StockAdjustmentLine(string Sku, string Name, string? UnitCode, decimal? Qty, string BaseUnitCode, decimal BaseQty, DateOnly? ExpiryDate);

public sealed record StockAdjustmentInfo(
    Guid Id, string Number, string LocationCode, string ReasonName, string? Notes, DateTime AdjustedAt, string TimeZone, string CreatedByName,
    string? ApprovedByName, string? StockCountNumber, IReadOnlyList<StockAdjustmentLine> Lines, ReceiptText? Receipt);

// ---- Stok Opname (stock.count) ------------------------------------------------------------------------------

public sealed record StockCountOption(Guid Id, string Code, string Name)
{
    public string Display => Code.Length == 0 ? Name : $"{Code} - {Name}";
}

public sealed record StockCountOptions(IReadOnlyList<StockCountOption> Locations, IReadOnlyList<StockCountOption> Categories, bool Blind);

public sealed record StockCountSummary(
    Guid Id, string Number, Guid LocationId, string LocationCode, string Scope, string Status, DateTime StartedAt, DateTime? SubmittedAt,
    string CreatedByName, int LineCount, string? Notes, string TimeZone, string? Decision = null, string? DecisionNotes = null,
    string Kind = Pos.Shared.Stock.StockCountRules.Regular)
{
    /// <summary>Menghitung / Menunggu pusat / Disetujui / Ditolak.</summary>
    public string StatusText => StockCountStatus.Text(Status, Decision);

    /// <summary>"Stok Awal" (go-live) or "Opname".</summary>
    public string KindText => StockCountStatus.KindText(Kind);
}

public static class StockCountStatus
{
    public static string KindText(string kind) => kind == Pos.Shared.Stock.StockCountRules.Opening ? "Stok Awal" : "Opname";

    public static string Text(string status, string? decision) => (status, decision) switch
    {
        ("COUNTING", _) => "Menghitung",
        (_, "APPROVED") => "Disetujui",
        (_, "REJECTED") => "Ditolak",
        _ => "Menunggu pusat",
    };
}

/// <param name="SystemQty">Null while counting blind.</param>
public sealed record StockCountLine(
    Guid Id, Guid ProductId, string Sku, string Name, string BaseUnitCode, string? UnitCode, decimal? EnteredQty, DateOnly? ExpiryDate,
    decimal CountedQty, decimal? SystemQty, bool IsZeroed, DateTime CountedAt, string CountedByName);

public sealed record StockCountInfo(
    Guid Id, string Number, Guid LocationId, string LocationCode, string Scope, IReadOnlyList<Guid> CategoryIds, string Status,
    DateTime StartedAt, DateTime? SubmittedAt, string? Notes, string CreatedByName, string TimeZone, bool Blind,
    IReadOnlyList<StockCountLine> Lines, string? Decision = null, string? DecisionNotes = null, string Kind = Pos.Shared.Stock.StockCountRules.Regular);

/// <summary>A bucket (product + expiry) with system stock nobody counted.</summary>
public sealed record UncountedProduct(Guid ProductId, string Sku, string Name, DateOnly? ExpiryDate, string BaseUnitCode, decimal? SystemQty)
{
    public string ExpiryText => ExpiryDate?.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture) ?? "";
}

public sealed record CountSheetRow(string Sku, string Name, string? Category, string BaseUnitCode, bool TrackExpiry);

/// <param name="Kind">REGULAR or OPENING ("Stok Awal": FULL, only for a location that never had a stock movement).</param>
public sealed record CreateStockCountRequest(
    Guid Id, Guid LocationId, string Scope, IReadOnlyList<Guid>? CategoryIds, string? Notes, string Kind = Pos.Shared.Stock.StockCountRules.Regular);

public sealed record CountLineRequest(Guid ProductUnitId, decimal Qty, DateOnly? ExpiryDate, Pos.Shared.Stock.CountMode Mode);

public interface INodeApi
{
    Task<LoginResult> LoginAsync(string username, string password, CancellationToken ct = default);

    /// <returns>The device's open shift, or null when none is open.</returns>
    Task<ShiftInfo?> GetCurrentShiftAsync(CancellationToken ct = default);

    Task<ShiftInfo> OpenShiftAsync(decimal openingCash, CancellationToken ct = default);

    /// <summary>"Tutup Shift" form data (figures hidden with blind count until closed).</summary>
    Task<ShiftSummary> GetShiftClosingAsync(Guid shiftId, CancellationToken ct = default);

    /// <summary>Closes the shift; the same request again returns the stored summary.</summary>
    Task<ShiftSummary> CloseShiftAsync(CloseShiftRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<ProductItem>> SearchProductsAsync(string query, CancellationToken ct = default);

    Task<IReadOnlyList<ProductItem>> GetProductUnitsAsync(Guid productId, CancellationToken ct = default);

    Task<IReadOnlyList<CustomerItem>> SearchCustomersAsync(string query, CancellationToken ct = default);

    /// <summary>Supervisor username + password approve one action for the logged-in user.</summary>
    Task<ApprovalResult> ApproveAsync(string action, string username, string password, CancellationToken ct = default);

    Task<CartCancellationResult> CancelCartAsync(
        Guid id, string reason, decimal totalAmount, IReadOnlyList<CartCancellationLine> lines, CancellationToken ct = default);

    Task<SalesConfig> GetSalesConfigAsync(CancellationToken ct = default);

    /// <summary>Sync with HQ as the Node Service sees it (text and colour computed there, with its clock).</summary>
    Task<SyncStatusInfo> GetSyncStatusAsync(CancellationToken ct = default);

    /// <summary>Dokumen Gagal Sinkron (sync.manage): outbox documents HQ refused or asked to send later.</summary>
    Task<IReadOnlyList<FailedOutboxItem>> GetFailedOutboxAsync(CancellationToken ct = default);

    /// <summary>The Node Service's version from /health (null when it cannot be read): the cashier warns on a mismatch.</summary>
    Task<string?> GetServerVersionAsync(CancellationToken ct = default);

    /// <summary>Aktivasi Perangkat: no credential needed (this PC has none yet).</summary>
    Task<DeviceActivationStatus> RequestActivationAsync(DeviceActivationRequest request, CancellationToken ct = default);

    /// <summary>Status of this PC's request; carries the credential once, right after HQ approved.</summary>
    Task<DeviceActivationStatus> CheckActivationAsync(Guid id, string claim, CancellationToken ct = default);

    /// <summary>Admin → Perangkat (device.view): the node's activation requests with HQ's decision.</summary>
    Task<IReadOnlyList<DeviceActivationItem>> GetDeviceActivationsAsync(CancellationToken ct = default);

    /// <summary>"Kirim ulang": queue the document again (HQ decides again on the next sync).</summary>
    Task<FailedOutboxItem> ResendOutboxAsync(long outboxId, CancellationToken ct = default);

    Task<SaleResult> CreateSaleAsync(CreateSaleRequest request, CancellationToken ct = default);

    /// <summary>A stored sale for printing (after payment and F5 reprint); always fresh from the Node Service.</summary>
    Task<SaleDetail> GetSaleAsync(Guid saleId, CancellationToken ct = default);

    /// <summary>Data Penjualan: branch dates, q = nota / member / cashier, paged.</summary>
    Task<SalesListPage> GetSalesAsync(DateOnly from, DateOnly to, string? q, int offset, int limit, CancellationToken ct = default);

    /// <summary>Reasons of one type (SALE_VOID, RETURN).</summary>
    Task<IReadOnlyList<ReasonItem>> GetReasonsAsync(string type, CancellationToken ct = default);

    /// <summary>Void of a sale whose shift is open; the same request id again returns the stored void.</summary>
    Task<SaleVoidInfo> VoidSaleAsync(Guid saleId, VoidSaleRequest request, CancellationToken ct = default);

    /// <summary>The nota to return, by id (Data Penjualan) or by number (typed / scanned).</summary>
    Task<ReturnSource> GetReturnSourceAsync(Guid? saleId, string? number, CancellationToken ct = default);

    /// <summary>Saves a return; the same id again returns the stored return.</summary>
    Task<SaleReturnInfo> CreateReturnAsync(CreateSaleReturnRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<SaleReturnSummary>> GetReturnsAsync(DateOnly from, DateOnly to, CancellationToken ct = default);

    Task<SaleReturnInfo> GetReturnAsync(Guid returnId, CancellationToken ct = default);

    Task<IReadOnlyList<StockLocation>> GetStockLocationsAsync(CancellationToken ct = default);

    /// <summary>Form Stok Total: one page of product × location rows.</summary>
    Task<StockTotalsPage> GetStockTotalsAsync(
        string? query, Guid? locationId, int offset, int limit, CancellationToken ct = default, bool includeEmpty = false);

    /// <summary>Form Cek Stok: one product's stock per expiry date.</summary>
    Task<StockExpiry> GetStockExpiryAsync(Guid productId, Guid? locationId, CancellationToken ct = default);

    /// <summary>Kartu Stok: branch dates from..to inclusive, one page of ledger rows.</summary>
    Task<StockCard> GetStockCardAsync(Guid productId, Guid? locationId, DateOnly from, DateOnly to, int offset, int limit, CancellationToken ct = default);

    /// <summary>Penyesuaian Stok: locations, ADJUSTMENT reasons and the approval limit.</summary>
    Task<StockAdjustmentOptions> GetStockAdjustmentOptionsAsync(CancellationToken ct = default);

    /// <exception cref="NodeApiException">Code adjust_approval_required: ask a supervisor and send again with the token.</exception>
    Task<StockAdjustmentInfo> CreateStockAdjustmentAsync(CreateStockAdjustmentRequest request, CancellationToken ct = default);

    /// <summary>Stok Opname: locations, categories and the blind-count setting.</summary>
    Task<StockCountOptions> GetStockCountOptionsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<StockCountSummary>> GetStockCountsAsync(string? status, CancellationToken ct = default);

    Task<StockCountInfo> CreateStockCountAsync(CreateStockCountRequest request, CancellationToken ct = default);

    Task<StockCountInfo> GetStockCountAsync(Guid countId, CancellationToken ct = default);

    /// <exception cref="NodeApiException">Code already_counted: ask Tambah/Ganti and send again with that mode.</exception>
    Task<StockCountLine> CountStockAsync(Guid countId, CountLineRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<UncountedProduct>> GetUncountedAsync(Guid countId, CancellationToken ct = default);

    Task<StockCountInfo> ZeroUncountedAsync(Guid countId, IReadOnlyList<UncountedProduct> buckets, CancellationToken ct = default);

    Task<StockCountInfo> SubmitStockCountAsync(Guid countId, CancellationToken ct = default);

    Task<IReadOnlyList<CountSheetRow>> GetCountSheetAsync(Guid countId, CancellationToken ct = default);

    /// <summary>Terima Barang: open POs of this node (search by PO number or supplier).</summary>
    Task<IReadOnlyList<OpenPurchaseOrder>> GetOpenPurchaseOrdersAsync(string? query, CancellationToken ct = default);

    Task<PurchaseOrderForReceipt> GetPurchaseOrderForReceiptAsync(Guid orderId, CancellationToken ct = default);

    Task<GoodsReceiptResult> CreateGoodsReceiptAsync(CreateGoodsReceiptRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<GoodsReceiptSummary>> GetGoodsReceiptsAsync(DateOnly from, DateOnly to, string? query, CancellationToken ct = default);

    Task<GoodsReceiptInfo> GetGoodsReceiptAsync(Guid receiptId, CancellationToken ct = default);

    /// <summary>Form Mutasi Lokasi: store the transfer (201 or the stored one for the same id).</summary>
    Task<LocationTransfer> CreateLocationTransferAsync(CreateLocationTransferRequest request, CancellationToken ct = default);

    /// <summary>FEFO preview per line from the current stock of the source location.</summary>
    Task<LocationTransferPreview> PreviewLocationTransferAsync(
        Guid fromLocationId, IReadOnlyList<LocationTransferLineRequest> lines, CancellationToken ct = default, Guid? toLocationId = null);

    /// <summary>Daftar Mutasi Lokasi: branch dates from..to inclusive, newest first.</summary>
    Task<IReadOnlyList<LocationTransferSummary>> GetLocationTransfersAsync(DateOnly from, DateOnly to, CancellationToken ct = default);

    Task<LocationTransfer> GetLocationTransferAsync(Guid transferId, CancellationToken ct = default);
}

public sealed record SupervisorCredentials(string Username, string Password);

/// <summary>Modal dialogs used by the sales screen (fakes in tests, WPF windows in the app).</summary>
public interface IDialogService
{
    /// <returns>The new quantity, or null when cancelled.</returns>
    decimal? AskQuantity(string productName, decimal current);

    /// <returns>Supervisor username + password, or null when cancelled.</returns>
    SupervisorCredentials? AskSupervisor(string purpose);

    /// <returns>The reason (never blank), or null when cancelled.</returns>
    string? AskCancelReason();

    bool Confirm(string message);

    /// <summary>F1: large product search; returns the chosen unit or null.</summary>
    ProductItem? PickProduct(string initialQuery);

    ProductItem? PickUnit(string productName, IReadOnlyList<ProductItem> units, Guid currentUnitId);

    CustomerItem? PickCustomer(string initialQuery);

    /// <summary>F6 "Bayar": the payment dialog; returns the saved sale, or null when closed without saving.</summary>
    SaleResult? ShowPayment(ViewModels.PaymentViewModel payment);

    /// <summary>After a successful sale: nota number and change, shown large.</summary>
    void ShowSaleResult(SaleResult result);

    /// <summary>The receipt on screen (no printer, or printing failed) with the reason.</summary>
    void ShowReceiptPreview(string message, IReadOnlyList<string> lines);

    /// <summary>A plain message with OK.</summary>
    void ShowMessage(string message);

    /// <summary>The "Tutup Shift" dialog; true when the shift was closed in it.</summary>
    bool ShowCloseShift(ViewModels.CloseShiftViewModel closeShift);

    /// <summary>A reason from the list plus Keterangan (both required); null when cancelled.</summary>
    ReasonChoice? AskReason(string title, string prompt, IReadOnlyList<ReasonItem> reasons);

    /// <summary>One line of text (e.g. a nota number to return); null when cancelled or empty.</summary>
    string? AskText(string title, string prompt);

    /// <summary>"Export to File": where to save; null when cancelled.</summary>
    string? AskSaveFile(string suggestedFileName);

    /// <summary>Stok Opname: a product counted before. Tambah (add) or Ganti (replace); null = cancelled.</summary>
    Pos.Shared.Stock.CountMode? AskAddOrReplace(string productName);

    /// <summary>A source document as monospace text (Kartu Stok double-click).</summary>
    /// <param name="actionText">An extra button (e.g. "Buat Mutasi Balik"); null = none.</param>
    /// <returns>True when the extra button was chosen.</returns>
    bool ShowDocumentDetail(string title, string message, IReadOnlyList<string> lines, string? actionText = null);
}

/// <summary>Switches between the top-level windows.</summary>
public interface INavigator
{
    void ShowLogin();

    void ShowOpenShift();

    void ShowMain();

    /// <summary>Aktivasi Perangkat: this PC has no (working) device credential.</summary>
    void ShowActivation();
}

/// <summary>The logged-in user, node and shift of this PC. One per application.</summary>
public sealed class SessionState
{
    public string? Token { get; private set; }
    public DateTime? TokenExpiresAt { get; private set; }
    public UserInfo? User { get; private set; }
    public NodeSummary? Node { get; private set; }
    public IReadOnlyList<string> Permissions { get; private set; } = [];
    public ShiftInfo? Shift { get; set; }

    /// <summary>
    /// Another cashier's shift is open on this PC and the user does not share it: selling is locked, the stock
    /// screens work, and a user with shift.close may close that shift.
    /// </summary>
    public ShiftInfo? ForeignShift { get; set; }

    public bool IsLoggedIn => Token is not null;

    /// <summary>The logged-in user has this permission ("*" grants all).</summary>
    public bool Has(string permission) =>
        Permissions.Contains(Pos.Shared.Auth.Permissions.All) || Permissions.Contains(permission, StringComparer.OrdinalIgnoreCase);

    public void SetLogin(LoginResult login)
    {
        ArgumentNullException.ThrowIfNull(login);
        Token = login.AccessToken;
        TokenExpiresAt = login.ExpiresAt;
        User = login.User;
        Node = login.Node;
        Permissions = login.Permissions;
        Shift = null;
        ForeignShift = null;
    }

    public void Clear()
    {
        Token = null;
        TokenExpiresAt = null;
        User = null;
        Node = null;
        Permissions = [];
        Shift = null;
        ForeignShift = null;
    }
}

public sealed record SaleUser(Guid Id, string Username, string FullName);

public sealed record SaleCustomer(Guid Id, string Code, string Name);

public sealed record SaleDetailLine(
    short LineNo, Guid ProductId, Guid ProductUnitId, string Sku, string Name, string UnitCode,
    decimal Qty, decimal UnitPrice, decimal DiscountAmount, decimal LineTotal);

public sealed record SaleDetailPayment(
    string Method, string MethodName, bool IsCash, bool IsCredit, decimal Amount, decimal? Tendered, decimal? ChangeGiven,
    string? Reference);

/// <summary>Receipt texts per field (settings receipt.store_name, address, city, phone, footer_1, footer_2).</summary>
public sealed record ReceiptText(
    string? StoreName, string? Address, string? City, string? Phone,
    [property: System.Text.Json.Serialization.JsonPropertyName("footer_1")] string? Footer1,
    [property: System.Text.Json.Serialization.JsonPropertyName("footer_2")] string? Footer2)
{
    public IReadOnlyList<string> HeaderLines => Pos.Shared.Printing.ReceiptTexts.Header(StoreName, Address, City, Phone);

    public IReadOnlyList<string> FooterLines => Pos.Shared.Printing.ReceiptTexts.Footer(Footer1, Footer2);
}

/// <summary>GET /api/v1/sales/{id}: a stored sale with everything its receipt needs.</summary>
/// <param name="SoldAt">UTC.</param>
/// <param name="TimeZone">IANA timezone of the selling branch.</param>
public sealed record SaleDetail(
    Guid Id,
    Guid NodeId,
    string Number,
    DateTime SoldAt,
    string TimeZone,
    SaleUser Cashier,
    SaleCustomer? Customer,
    decimal Subtotal,
    decimal DiscountAmount,
    decimal? DiscountPct,
    decimal RoundingAmount,
    decimal Total,
    decimal CreditAmount,
    decimal Change,
    DateOnly? DueDate,
    string? Notes,
    IReadOnlyList<SaleDetailLine> Lines,
    IReadOnlyList<SaleDetailPayment> Payments,
    ReceiptText Receipt);

public sealed record StockLocation(Guid Id, string Code, string Name, string Type, bool IsSellable)
{
    public string Display => $"{Code} - {Name}";
}

/// <summary>One product at one location (Form Stok Total). No purchase price or cost at a node.</summary>
public sealed record StockTotalRow(
    Guid ProductId,
    string Sku,
    string Name,
    string? Category,
    string? Brand,
    string? ShelfLocation,
    Guid LocationId,
    string LocationCode,
    string LocationName,
    string BaseUnitCode,
    bool BaseAllowDecimal,
    string DisplayUnitCode,
    decimal DisplayConversion,
    decimal BaseQty)
{
    /// <summary>"1 BOX 14 PCS" (same format as the cashier's Stok column).</summary>
    public string StockText => Pos.Shared.Units.StockDisplay.Format(BaseQty, DisplayUnitCode, DisplayConversion, BaseUnitCode, BaseAllowDecimal);
}

public sealed record StockTotalsPage(int Total, int Offset, int Limit, IReadOnlyList<StockTotalRow> Items);

public sealed record StockExpiryRow(Guid LocationId, string LocationCode, DateOnly? ExpiryDate, decimal BaseQty, string Status);

public sealed record StockExpiry(
    Guid ProductId,
    string Sku,
    string Name,
    string BaseUnitCode,
    bool BaseAllowDecimal,
    string DisplayUnitCode,
    decimal DisplayConversion,
    bool TrackExpiry,
    DateOnly Today,
    int WarningDays,
    IReadOnlyList<StockExpiryRow> Rows);

/// <summary>One ledger row of the Kartu Stok (quantities in the base unit).</summary>
/// <param name="OccurredAt">UTC.</param>
public sealed record StockCardRow(
    Guid LedgerId,
    DateTime OccurredAt,
    string DocType,
    string DocLabel,
    Guid DocId,
    string? DocNumber,
    string? UserName,
    Guid LocationId,
    string LocationCode,
    DateOnly? ExpiryDate,
    decimal QtyIn,
    decimal QtyOut,
    decimal Balance);

/// <summary>GET /api/v1/stock/card: totals over the whole range, one page of rows.</summary>
public sealed record StockCard(
    Guid ProductId,
    string Sku,
    string Name,
    string BaseUnitCode,
    bool BaseAllowDecimal,
    Guid? LocationId,
    DateOnly From,
    DateOnly To,
    string TimeZone,
    decimal OpeningBalance,
    decimal TotalIn,
    decimal TotalOut,
    decimal ClosingBalance,
    int TotalRows,
    int Offset,
    int Limit,
    IReadOnlyList<StockCardRow> Rows);

/// <summary>Node Service UTC times shown in the branch's timezone.</summary>
public static class BranchTime
{
    public static DateTime ToLocal(DateTime value, string timeZone)
    {
        var utc = value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value.ToUniversalTime(), DateTimeKind.Utc);
        try
        {
            return TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById(timeZone));
        }
        catch (TimeZoneNotFoundException)
        {
            return utc.ToLocalTime();
        }
    }
}

public sealed record LocationTransferLineRequest(Guid ProductUnitId, decimal Qty);

/// <param name="Id">UUID v7 created here; sent again after a network failure so the transfer is stored once.</param>
public sealed record CreateLocationTransferRequest(
    Guid Id, Guid FromLocationId, Guid ToLocationId, IReadOnlyList<LocationTransferLineRequest> Lines, string? Notes,
    Guid? ReversesId = null);

public sealed record ExpiryQty(DateOnly? ExpiryDate, decimal BaseQty);

/// <summary>FEFO preview of one entered line (base units): what saving would take from the source.</summary>
public sealed record LocationTransferPreviewLine(
    int LineNo, Guid ProductId, Guid ProductUnitId, decimal Qty, decimal BaseQty, string BaseUnitCode,
    decimal StockAtSource, decimal Available, decimal Shortage, IReadOnlyList<ExpiryQty> Allocations);

public sealed record LocationTransferPreview(DateOnly Today, IReadOnlyList<LocationTransferPreviewLine> Lines);

public sealed record LocationTransferLine(
    int LineNo, Guid ProductId, string Sku, string Name, Guid? ProductUnitId, string UnitCode, decimal? Qty,
    string BaseUnitCode, decimal BaseQty, IReadOnlyList<ExpiryQty> Expiries);

/// <param name="TransferredAt">UTC.</param>
public sealed record LocationTransfer(
    Guid Id, Guid NodeId, string Number, Guid FromLocationId, string FromLocationCode, Guid ToLocationId, string ToLocationCode,
    DateTime TransferredAt, string TimeZone, string? Notes, Guid CreatedBy, string CreatedByName, IReadOnlyList<LocationTransferLine> Lines,
    Guid? ReversesId = null, string? ReversesNumber = null, Guid? ReversedById = null, string? ReversedByNumber = null);

public sealed record LocationTransferSummary(
    Guid Id, string Number, DateTime TransferredAt, string FromLocationCode, string ToLocationCode, string CreatedByName,
    int LineCount, string? Notes, string TimeZone);

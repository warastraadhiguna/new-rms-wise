using System.Text.Json;

namespace Pos.Shared.Auth;

/// <summary>Permission names checked by the Node Service.</summary>
public static class Permissions
{
    public const string All = "*";
    public const string ShiftOpen = "shift.open";
    public const string ShiftClose = "shift.close";
    public const string SaleCreate = "sale.create";

    /// <summary>Sell on a shift opened by another user (otherwise only the shift owner may sell).</summary>
    public const string ShiftShare = "shift.share";

    /// <summary>Supervisor: approve a sale discount above the cashier's <c>discount.max</c>.</summary>
    public const string SaleDiscountOverride = "sale.discount.override";

    /// <summary>Supervisor: approve deleting a line from the cart.</summary>
    public const string SaleLineDelete = "sale.line.delete";

    /// <summary>Store/warehouse admin screens: Stok Total, Cek Stok, Kartu Stok (no purchase prices or cost at a node).</summary>
    public const string StockView = "stock.view";

    /// <summary>Form Mutasi Lokasi: move stock between locations of this node.</summary>
    public const string StockTransfer = "stock.transfer";

    /// <summary>Admin: rebuild stock_balances from stock_ledger after the integrity check found a difference.</summary>
    public const string StockRebuild = "stock.rebuild";

    /// <summary>Data Penjualan without the cashier's day limit (setting sales.cashier_history_days).</summary>
    public const string SaleHistory = "sale.history";

    /// <summary>Void a sale of a shift that is still open (otherwise a supervisor approves it).</summary>
    public const string SaleVoid = "sale.void";

    /// <summary>Supervisor: approve a return after the return window (setting returns.window_days).</summary>
    public const string SaleReturnLate = "sale.return.late";

    /// <summary>Admin: see outbox documents HQ refused and send them again (Dokumen Gagal Sinkron).</summary>
    public const string SyncManage = "sync.manage";

    /// <summary>Terima Barang against a PO from HQ (store admin, warehouse staff).</summary>
    public const string GoodsReceive = "goods.receive";

    /// <summary>Stok Opname: count stock in sessions and submit them to HQ.</summary>
    public const string StockCount = "stock.count";

    /// <summary>Penyesuaian Stok manual (hilang, rusak, dibuang, kedaluwarsa).</summary>
    public const string StockAdjust = "stock.adjust";

    /// <summary>Supervisor: approve a Penyesuaian Stok above setting stock.adjust_approval_qty (or make one without asking).</summary>
    public const string StockAdjustApprove = "stock.adjust.approve";

    /// <summary>Store admin: see this node's device activation requests and HQ's decisions (Perangkat).</summary>
    public const string DeviceView = "device.view";

    /// <summary>Actions a supervisor can approve with a PIN.</summary>
    public static IReadOnlyList<string> ApprovalActions { get; } = [SaleLineDelete, SaleDiscountOverride, SaleVoid, SaleReturnLate, StockAdjustApprove];
}

/// <summary>
/// The merged permissions of a user's roles (<c>roles.permissions</c>, a JSON array of strings such as
/// <c>["sale.create","discount.max:10"]</c>). <c>"*"</c> grants everything. Names are lower-case.
/// </summary>
public sealed class PermissionSet
{
    private readonly SortedSet<string> _names;

    private PermissionSet(IEnumerable<string> names) =>
        _names = new SortedSet<string>(
            names.Select(n => n.Trim().ToLowerInvariant()).Where(n => n.Length > 0),
            StringComparer.Ordinal);

    public IReadOnlyCollection<string> Names => _names;

    public bool Has(string permission) =>
        _names.Contains(Permissions.All) || _names.Contains(permission.Trim().ToLowerInvariant());

    public static PermissionSet FromNames(IEnumerable<string> names) => new(names);

    /// <summary>
    /// Permissions present in both sets; <c>"*"</c> on one side keeps the other side. Used to keep only the
    /// token's permissions that the user still has, so revocations apply at once and grants need a new login.
    /// </summary>
    public PermissionSet Intersect(PermissionSet other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (_names.Contains(Permissions.All))
            return other;
        if (other._names.Contains(Permissions.All))
            return this;
        return new PermissionSet(_names.Where(other._names.Contains));
    }

    /// <exception cref="FormatException">A role's permissions are not a JSON array of strings.</exception>
    public static PermissionSet FromRoleJson(IEnumerable<string?> rolePermissions)
    {
        var names = new List<string>();
        foreach (var json in rolePermissions)
        {
            if (string.IsNullOrWhiteSpace(json))
                continue;

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Null)
                    continue;
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    throw new FormatException($"Role permissions must be a JSON array: {json}");

                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    names.Add(item.ValueKind == JsonValueKind.String
                        ? item.GetString()!
                        : throw new FormatException($"Role permissions must be strings: {json}"));
                }
            }
            catch (JsonException ex)
            {
                throw new FormatException($"Role permissions are not valid JSON: {json}", ex);
            }
        }

        return new PermissionSet(names);
    }
}

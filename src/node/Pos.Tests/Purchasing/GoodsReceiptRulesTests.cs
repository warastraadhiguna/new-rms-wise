using Pos.Shared.Purchasing;

namespace Pos.Tests.Purchasing;

public class GoodsReceiptRulesTests
{
    private static readonly Guid Display = Guid.CreateVersion7();

    /// <summary>10 BOX of 12 ordered, 30 PCS (2.5 BOX) received earlier.</summary>
    private static PurchaseOrderLineState Box(decimal receivedBase = 30m, bool trackExpiry = false, bool allowDecimal = false) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "BOX", 10m, 12m, receivedBase, trackExpiry, allowDecimal);

    [Fact]
    public void Remaining_and_received_are_in_the_po_unit_and_never_below_zero()
    {
        Assert.Equal(7.5m, GoodsReceiptRules.RemainingQty(Box()));
        Assert.Equal(2.5m, GoodsReceiptRules.ReceivedQty(Box()));
        Assert.Equal(10m, GoodsReceiptRules.RemainingQty(Box(receivedBase: 0m)));
        Assert.Equal(0m, GoodsReceiptRules.RemainingQty(Box(receivedBase: 150m)));
    }

    [Fact]
    public void One_line_per_expiry_date_with_good_and_damaged_in_base_units()
    {
        var line = Box(trackExpiry: true);
        var plan = GoodsReceiptRules.Plan([line],
        [
            new ReceiptEntry(line.LineId, 3m, 0m, new DateOnly(2027, 3, 31), Display),
            new ReceiptEntry(line.LineId, 2m, 1m, new DateOnly(2027, 6, 30), Display),
        ]);

        Assert.Equal(2, plan.Lines.Count);
        Assert.Equal([1, 2], plan.Lines.Select(l => l.LineNo));
        Assert.Equal(36m, plan.Lines[0].BaseQty);
        Assert.Equal(0m, plan.Lines[0].DamagedBaseQty);
        Assert.Equal(24m, plan.Lines[1].BaseQty);
        Assert.Equal(12m, plan.Lines[1].DamagedBaseQty);
        Assert.Equal(new DateOnly(2027, 6, 30), plan.Lines[1].ExpiryDate);
        Assert.Equal(line.ProductUnitId, plan.Lines[1].ProductUnitId);
        Assert.Empty(plan.Warnings);                             // 6 of 7.5 remaining
    }

    [Fact]
    public void Receiving_more_than_remaining_is_a_warning_counting_damaged_too()
    {
        var line = Box();
        var plan = GoodsReceiptRules.Plan([line],
        [
            new ReceiptEntry(line.LineId, 6m, 0m, null, Display),
            new ReceiptEntry(line.LineId, 1m, 1m, null, Display),
        ]);

        var warning = Assert.Single(plan.Warnings);
        Assert.Equal(7.5m, warning.RemainingQty);
        Assert.Equal(8m, warning.ReceivingQty);
        Assert.Equal(0.5m, warning.ExcessQty);
        Assert.Equal(2, plan.Lines.Count);                       // saved anyway
    }

    [Fact]
    public void A_fully_received_line_warns_for_anything_more()
    {
        var line = Box(receivedBase: 120m);
        var warning = Assert.Single(GoodsReceiptRules.Plan([line], [new ReceiptEntry(line.LineId, 1m, 0m, null, Display)]).Warnings);
        Assert.Equal(0m, warning.RemainingQty);
        Assert.Equal(1m, warning.ExcessQty);
    }

    [Fact]
    public void Products_outside_the_po_are_refused()
    {
        var ex = Assert.Throws<GoodsReceiptException>(() =>
            GoodsReceiptRules.Plan([Box()], [new ReceiptEntry(Guid.CreateVersion7(), 1m, 0m, null, Display)]));
        Assert.Equal("not_in_po", ex.Code);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, 2)]
    [InlineData(2, -1)]
    public void Quantities_may_not_be_negative_or_both_zero(int good, int damaged)
    {
        var line = Box();
        var ex = Assert.Throws<GoodsReceiptException>(() =>
            GoodsReceiptRules.Plan([line], [new ReceiptEntry(line.LineId, good, damaged, null, Display)]));
        Assert.Equal("invalid_quantity", ex.Code);
    }

    [Fact]
    public void Only_damaged_goods_is_a_valid_line()
    {
        var line = Box();
        var planned = Assert.Single(GoodsReceiptRules.Plan([line], [new ReceiptEntry(line.LineId, 0m, 2m, null, Display)]).Lines);
        Assert.Equal(0m, planned.BaseQty);
        Assert.Equal(24m, planned.DamagedBaseQty);
    }

    [Fact]
    public void Units_without_decimals_need_whole_numbers()
    {
        var line = Box();
        var ex = Assert.Throws<GoodsReceiptException>(() =>
            GoodsReceiptRules.Plan([line], [new ReceiptEntry(line.LineId, 1.5m, 0m, null, Display)]));
        Assert.Equal("invalid_quantity", ex.Code);

        var kg = Box(allowDecimal: true);
        Assert.Equal(18m, GoodsReceiptRules.Plan([kg], [new ReceiptEntry(kg.LineId, 1.5m, 0m, null, Display)]).Lines[0].BaseQty);
    }

    [Fact]
    public void Expiry_is_required_only_when_the_product_tracks_it()
    {
        var tracked = Box(trackExpiry: true);
        var ex = Assert.Throws<GoodsReceiptException>(() =>
            GoodsReceiptRules.Plan([tracked], [new ReceiptEntry(tracked.LineId, 1m, 0m, null, Display)]));
        Assert.Equal("expiry_required", ex.Code);

        // A product without expiry tracking keeps no date even when one was typed.
        var plain = Box();
        Assert.Null(GoodsReceiptRules.Plan([plain], [new ReceiptEntry(plain.LineId, 1m, 0m, new DateOnly(2027, 1, 1), Display)]).Lines[0].ExpiryDate);
    }

    [Fact]
    public void An_empty_receipt_is_refused()
    {
        Assert.Equal("no_lines", Assert.Throws<GoodsReceiptException>(() => GoodsReceiptRules.Plan([Box()], [])).Code);
    }
}

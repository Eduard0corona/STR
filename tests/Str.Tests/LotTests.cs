using Str.Domain.Traceability;

namespace Str.Tests;

public class LotTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void New_lot_is_pending()
    {
        var lot = new Lot("  L-001 ", Now);

        Assert.Equal("L-001", lot.Code);
        Assert.Equal(LotStatus.Pending, lot.Status);
    }

    [Fact]
    public void Activate_sets_batch_and_status()
    {
        var lot = new Lot("L-001", Now);

        lot.Activate(42, Now);

        Assert.Equal(LotStatus.Active, lot.Status);
        Assert.Equal(42, lot.SizerBatchId);
        Assert.Equal(Now, lot.ActivatedAt);
    }

    [Fact]
    public void Activate_twice_keeps_the_first_batch()
    {
        var lot = new Lot("L-001", Now);
        lot.Activate(42, Now);

        lot.Activate(99, Now.AddMinutes(5));

        Assert.Equal(42, lot.SizerBatchId);
        Assert.Equal(Now, lot.ActivatedAt);
    }

    [Fact]
    public void Closed_lot_cannot_be_activated()
    {
        var lot = new Lot("L-001", Now);
        lot.Activate(42, Now);
        lot.Close(Now);

        Assert.Throws<InvalidOperationException>(() => lot.Activate(43, Now));
    }

    [Fact]
    public void Close_only_applies_to_an_active_lot()
    {
        var lot = new Lot("L-001", Now);

        lot.Close(Now);

        Assert.Equal(LotStatus.Pending, lot.Status);
        Assert.Null(lot.ClosedAt);
    }

    [Fact]
    public void Reopen_returns_a_closed_lot_to_pending_without_its_batch()
    {
        var lot = new Lot("L-001", Now);
        lot.Activate(42, Now);
        lot.Close(Now);

        lot.Reopen();

        Assert.Equal(LotStatus.Pending, lot.Status);
        Assert.Null(lot.SizerBatchId);
        Assert.Null(lot.ClosedAt);
    }
}

public class InboundBinTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Bin_in_review_cannot_be_weighed()
    {
        var bin = InboundBin.NeedsReview("recepcion", "X", "Lote no registrado", Now);

        Assert.False(bin.CanBeWeighed);
        Assert.Throws<InvalidOperationException>(() => bin.SetWeight(400m, Now));
    }

    [Fact]
    public void Released_bin_can_be_weighed()
    {
        var lot = new Lot("X", Now);
        var bin = InboundBin.NeedsReview("recepcion", "X", "Lote no registrado", Now);

        bin.Release(lot, "ana", Now);
        bin.SetWeight(400m, Now);

        Assert.Equal(InboundBinStatus.Released, bin.Status);
        Assert.Equal("ana", bin.ReviewedBy);
        Assert.Equal(400m, bin.NetWeightKg);
    }

    [Fact]
    public void A_bin_cannot_be_reviewed_twice()
    {
        var bin = InboundBin.NeedsReview("recepcion", "X", "Lote no registrado", Now);
        bin.Reject("ana", Now);

        Assert.Throws<InvalidOperationException>(() => bin.Reject("ana", Now));
        Assert.Throws<InvalidOperationException>(() => bin.Release(new Lot("X", Now), "ana", Now));
    }

    [Fact]
    public void A_validated_bin_cannot_be_rejected()
    {
        var bin = InboundBin.Validated("recepcion", new Lot("X", Now), Now);

        Assert.Throws<InvalidOperationException>(() => bin.Reject("ana", Now));
    }
}

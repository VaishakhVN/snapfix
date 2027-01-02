using SnapFix.Api.Modules.Inventory.Domain;

namespace SnapFix.UnitTests.Inventory;

/// <summary>
/// The weighted-average arithmetic (ADR 0027, D15). The stock value is changed only by the movements' own amounts, so it must equal
/// the sum of those amounts exactly, however long the history, and must return to zero when the stock is gone.
/// </summary>
public sealed class StockValuationTests
{
    [Fact]
    public void A_receipt_adds_its_value_and_the_average_follows_the_weighted_cost()
    {
        var balance = StockBalance.Empty(Guid.NewGuid(), Guid.NewGuid());
        balance.Receive(10, 2m);
        balance.Receive(10, 3m);

        Assert.Equal(20, balance.OnHand);
        Assert.Equal(50m, balance.Value);
        Assert.Equal(2.5m, balance.AverageCost);
    }

    [Fact]
    public void Taking_the_whole_stock_removes_all_of_its_value_so_no_rounding_is_left_behind()
    {
        var balance = StockBalance.Empty(Guid.NewGuid(), Guid.NewGuid());
        balance.Receive(3, 1.3333m);

        Assert.Equal(3.9999m, balance.Value);
        var removed = balance.Remove(3);

        Assert.Equal(3.9999m, removed);
        Assert.Equal(0m, balance.Value);
        Assert.Equal(0, balance.OnHand);
    }

    [Fact]
    public void Removing_part_of_the_stock_takes_its_proportional_value()
    {
        var balance = StockBalance.Empty(Guid.NewGuid(), Guid.NewGuid());
        balance.Receive(4, 2.5m);

        Assert.Equal(2.5m, balance.Remove(1));
        Assert.Equal(7.5m, balance.Value);
        Assert.Equal(3, balance.OnHand);
    }

    [Fact]
    public void Taking_more_than_is_on_hand_is_refused_by_the_valuation_itself()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => StockValuation.ValueRemoved(2, 4m, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => StockValuation.ValueRemoved(2, 4m, 0));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(20260101)]
    public void The_value_equals_the_sum_of_its_movements_exactly_over_a_long_random_history(int seed)
    {
        var random = new Random(seed);
        var balance = StockBalance.Empty(Guid.NewGuid(), Guid.NewGuid());
        var partId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var now = DateTimeOffset.UnixEpoch;
        var movements = new List<StockMovement>();

        for (var step = 0; step < 5000; step++)
        {
            var draw = random.Next(10);
            if (draw < 6 || balance.OnHand == 0)
            {
                // Odd unit costs, so the per-receipt rounding actually happens.
                var cost = Math.Round((decimal)random.NextDouble() * 9.9999m, 4, MidpointRounding.ToEven) + 0.0001m;
                movements.Add(StockMovement.Shelf(balance, ShelfChange.Receipt(Guid.NewGuid(), partId, random.Next(1, 40), cost, actor), now));
            }
            else
            {
                var quantity = random.Next(1, balance.OnHand + 1);
                movements.Add(StockMovement.Shelf(balance, ShelfChange.WriteOff(Guid.NewGuid(), partId, quantity, "Test", actor), now));
            }
        }

        // The stored value is exactly what the movements say it is: nothing drifts, however many roundings happened.
        Assert.Equal(movements.Sum(m => m.ValueDelta), balance.Value);
        Assert.Equal(movements.Last().ValueAfter, balance.Value);
        Assert.True(balance.Value >= 0m);
        Assert.Equal(movements.Sum(m => m.Kind == StockMovementKind.Receipt ? m.Quantity : -m.Quantity), balance.OnHand);
    }

    [Fact]
    public void A_receipt_movement_records_the_cost_its_value_and_the_stock_after_it()
    {
        var balance = StockBalance.Empty(Guid.NewGuid(), Guid.NewGuid());
        var movement = StockMovement.Shelf(
            balance, ShelfChange.Receipt(Guid.NewGuid(), Guid.NewGuid(), 4, 1.25m, Guid.NewGuid()), DateTimeOffset.UnixEpoch);

        Assert.Equal(StockMovementKind.Receipt, movement.Kind);
        Assert.Equal(1.25m, movement.UnitCost);
        Assert.Equal(5m, movement.ValueDelta);
        Assert.Equal(5m, movement.ValueAfter);
        Assert.Equal(4, movement.OnHandAfter);
    }

    [Fact]
    public void A_write_off_records_no_unit_cost_and_a_negative_value_change()
    {
        var balance = StockBalance.Empty(Guid.NewGuid(), Guid.NewGuid());
        balance.Receive(4, 2m);
        var movement = StockMovement.Shelf(
            balance, ShelfChange.WriteOff(Guid.NewGuid(), Guid.NewGuid(), 1, "Dropped", Guid.NewGuid()), DateTimeOffset.UnixEpoch);

        Assert.Null(movement.UnitCost);
        Assert.Equal(-2m, movement.ValueDelta);
        Assert.Equal(6m, movement.ValueAfter);
    }

    [Theory]
    [InlineData("A1", true)]
    [InlineData("brake-pad-40", true)]
    [InlineData("-leading", false)]
    [InlineData("has space", false)]
    [InlineData("line-feed\n", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789ABCDEFG", false)]
    public void A_sku_is_letters_digits_and_hyphens_up_to_forty_characters(string? sku, bool valid) =>
        Assert.Equal(valid, Part.IsValidSku(sku));
}

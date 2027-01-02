using SnapFix.Api.Modules.Inventory.Domain;

namespace SnapFix.UnitTests.Inventory;

/// <summary>
/// Reserving, using and returning stock (ADR 0027, decisions 4, 6 and 7, R10 and D15): a use takes reserved units only, and a return gives
/// back exactly what its use took.
/// </summary>
public sealed class StockRulesTests
{
    private static readonly Guid PartId = Guid.NewGuid();
    private static readonly Guid WorkOrderId = Guid.NewGuid();
    private static readonly Guid EstimateId = Guid.NewGuid();
    private static readonly Guid LineId = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    [Fact]
    public void A_reservation_takes_what_is_available_and_no_more()
    {
        var balance = Stocked(3, 2m);

        Assert.Equal(2, balance.Reserve(2));
        Assert.Equal(1, balance.Reserve(5));
        Assert.Equal(0, balance.Reserve(1));

        Assert.Equal((3, 3, 0), (balance.OnHand, balance.Reserved, balance.Available));
        Assert.Throws<ArgumentOutOfRangeException>(() => balance.Reserve(0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3)]
    public void Only_reserved_units_are_used_or_released(int quantity)
    {
        // Five units are on the shelf, but only two of them are reserved.
        var balance = Stocked(5, 2m);
        balance.Reserve(2);
        var version = balance.Version;

        Assert.Throws<InvalidOperationException>(() => balance.Consume(quantity));
        Assert.Throws<InvalidOperationException>(() => balance.Release(quantity));
        Assert.Equal((5, 2, 10m, version), (balance.OnHand, balance.Reserved, balance.Value, balance.Version));
    }

    [Fact]
    public void A_use_leaves_the_shelf_and_the_reservation_together_at_the_average_cost()
    {
        var balance = Stocked(2, 10m);
        balance.Receive(2, 20m);
        balance.Reserve(3);

        var use = Used(balance, 2);

        Assert.Equal((2, 1, 30m), (balance.OnHand, balance.Reserved, balance.Value));
        Assert.Equal((StockMovementKind.Consume, 2, 15m, -30m, 30m, 2), (use.Kind, use.Quantity, use.UnitCost, use.ValueDelta, use.ValueAfter, use.OnHandAfter));
        Assert.Equal((WorkOrderId, EstimateId, LineId, null), (use.WorkOrderId, use.EstimateId, use.EstimateLineId, use.ConsumptionId));
    }

    [Fact]
    public void A_return_names_its_use_and_comes_back_unreserved_at_the_cost_it_left_with()
    {
        var balance = Stocked(2, 10m);
        balance.Reserve(2);
        var use = Used(balance, 2);
        balance.Receive(1, 100m);

        var back = StockMovement.Returned(balance, use, 2, 20m, 1, "Wrong size", Actor, Now);

        Assert.Equal((2, 0, 110m), (balance.OnHand, balance.Reserved, balance.Value));
        Assert.Equal((StockMovementKind.Return, 1, 10m, 10m), (back.Kind, back.Quantity, back.UnitCost, back.ValueDelta));
        Assert.Equal((use.Id, WorkOrderId, LineId, "Wrong size"), (back.ConsumptionId, back.WorkOrderId, back.EstimateLineId, back.Reason));
        Assert.Throws<InvalidOperationException>(() => StockMovement.Returned(balance, back, 1, 10m, 1, "Again", Actor, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => StockMovement.Returned(balance, use, 1, 10m, 2, "Too many", Actor, Now));
    }

    [Fact]
    public void A_shelf_change_is_a_repeat_only_when_nothing_about_it_differs()
    {
        var change = ShelfChange.CountUp(Guid.NewGuid(), PartId, 2, 1.5m, "Found", Actor);
        var recorded = StockMovement.Shelf(Stocked(1, 2m), change, Now);

        // An amount is the same however many decimals it was written with.
        Assert.True(recorded.Records(change with { UnitCost = 1.50m }));
        Assert.All(
            new[]
            {
                change with { SubmissionId = Guid.NewGuid() },
                change with { Kind = StockMovementKind.Receipt },
                change with { PartId = Guid.NewGuid() },
                change with { Quantity = 3 },
                change with { UnitCost = 1.51m },
                change with { Reason = "found" },
                change with { ActorUserId = Guid.NewGuid() },
            },
            other => Assert.False(recorded.Records(other)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(20260101)]
    public void Uses_and_returns_do_not_drift_from_the_exact_value_however_long_the_history(int seed)
    {
        // The same history is kept in 28 digits. The stored value may differ from it by the rounding of single steps, but the
        // difference must not grow with the history: after twenty thousand changes it is still below one cent (D15).
        var random = new Random(seed);
        var balance = StockBalance.Empty(Guid.NewGuid(), PartId);
        var (exact, recorded, worst) = (0m, 0m, 0m);
        var uses = new List<(StockMovement Use, int Out, decimal Value, decimal Exact)>();

        for (var step = 0; step < 20_000; step++)
        {
            var draw = random.Next(10);
            if (draw < 3 || balance.OnHand == 0)
            {
                var (quantity, cost) = (random.Next(1, 20), random.Next(1, 50_000) / 100m);
                recorded += StockMovement.Shelf(balance, ShelfChange.Receipt(Guid.NewGuid(), PartId, quantity, cost, Actor), Now).ValueDelta;
                exact += quantity * cost;
            }
            else if (draw < 8 || uses.Count == 0)
            {
                var (onHand, quantity) = (balance.OnHand, random.Next(1, Math.Min(balance.OnHand, 7) + 1));
                balance.Reserve(quantity);
                var use = Used(balance, quantity);
                var share = exact * quantity / onHand;
                recorded += use.ValueDelta;
                exact -= share;
                uses.Add((use, quantity, -use.ValueDelta, share));
            }
            else
            {
                var index = random.Next(uses.Count);
                var (use, outstanding, value, exactValue) = uses[index];
                var quantity = random.Next(1, outstanding + 1);
                var back = StockMovement.Returned(balance, use, outstanding, value, quantity, "Test", Actor, Now);
                var share = exactValue * quantity / outstanding;
                recorded += back.ValueDelta;
                exact += share;
                uses[index] = (use, outstanding - quantity, value - back.ValueDelta, exactValue - share);
                if (quantity == outstanding)
                {
                    // All of it is back, so all of its cost is back, to the last decimal (R10).
                    Assert.Equal(0m, uses[index].Value);
                    uses.RemoveAt(index);
                }
            }

            Assert.Equal(recorded, balance.Value);
            worst = Math.Max(worst, Math.Abs(balance.Value - exact));
        }

        Assert.True(worst < 0.01m, $"The stored value drifted from the exact one by {worst}.");
    }

    [Fact]
    public void Every_kind_of_movement_has_its_effect_on_the_shelf_the_reservation_and_the_use()
    {
        var effects = Enum.GetValues<StockMovementKind>()
            .ToDictionary(k => k, k => (StockEffects.OnHand(k), StockEffects.Reserved(k), StockEffects.Consumed(k)));

        Assert.Equal(
            new Dictionary<StockMovementKind, (int, int, int)>
            {
                [StockMovementKind.Receipt] = (1, 0, 0),
                [StockMovementKind.AdjustIn] = (1, 0, 0),
                [StockMovementKind.AdjustOut] = (-1, 0, 0),
                [StockMovementKind.WriteOff] = (-1, 0, 0),
                [StockMovementKind.Reserve] = (0, 1, 0),
                [StockMovementKind.Release] = (0, -1, 0),
                [StockMovementKind.Consume] = (-1, -1, 1),
                [StockMovementKind.Return] = (1, 0, -1),
                [StockMovementKind.Waive] = (0, 0, 0),
            },
            effects);
    }

    private static StockBalance Stocked(int quantity, decimal unitCost)
    {
        var balance = StockBalance.Empty(Guid.NewGuid(), PartId);
        balance.Receive(quantity, unitCost);
        return balance;
    }

    private static StockMovement Used(StockBalance balance, int quantity) =>
        StockMovement.Consumed(balance, PartId, quantity, WorkOrderId, EstimateId, LineId, Actor, Now);
}

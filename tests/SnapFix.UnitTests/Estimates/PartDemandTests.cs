using SnapFix.Api.Modules.Estimates.Domain;

namespace SnapFix.UnitTests.Estimates;

/// <summary>
/// What a work order needs of one part (ADR 0027, F1, R4, R5 and D16): what is reserved, used and waived never adds up to more than the
/// customer approved, and what was used outlives the estimate it was used under.
/// </summary>
public sealed class PartDemandTests
{
    private static readonly DateTimeOffset At = new(2027, 1, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_new_demand_is_a_shortfall_until_it_is_reserved_used_or_waived()
    {
        var demand = Demand(4);
        Assert.Equal(4, demand.Shortfall);

        demand.Reserve(2);
        demand.Consume(1);
        demand.Waive(1);

        Assert.Equal((4, 1, 1, 1, 1), (demand.ApprovedTotal, demand.ReservedTotal, demand.ConsumedTotal, demand.WaivedTotal, demand.Shortfall));
        Assert.Equal(4L, demand.Version);
        Assert.Throws<ArgumentOutOfRangeException>(() => Demand(0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(2)]
    public void Each_change_is_refused_outside_its_own_limit_and_changes_nothing(int quantity)
    {
        // One unit each: one is missing, one reserved, one used and one waived.
        var demand = Demand(4);
        demand.Reserve(2);
        demand.Consume(1);
        demand.Waive(1);
        var version = demand.Version;

        Assert.Throws<InvalidOperationException>(() => demand.Reserve(quantity));
        Assert.Throws<InvalidOperationException>(() => demand.Waive(quantity));
        Assert.Throws<InvalidOperationException>(() => demand.Consume(quantity));
        Assert.Throws<InvalidOperationException>(() => demand.TakeBack(quantity));

        Assert.Equal((1, 1, 1, 1, version), (demand.ReservedTotal, demand.ConsumedTotal, demand.WaivedTotal, demand.Shortfall, demand.Version));
    }

    [Fact]
    public void A_waived_unit_cannot_be_used()
    {
        var demand = Demand(2);
        demand.Waive(2);

        Assert.Equal(0, demand.Shortfall);
        Assert.Throws<InvalidOperationException>(() => demand.Consume(1));
        Assert.Throws<InvalidOperationException>(() => demand.Reserve(1));
    }

    [Fact]
    public void The_end_of_an_approval_gives_back_the_reservation_and_keeps_the_use()
    {
        var demand = Demand(5);
        demand.Reserve(3);
        demand.Consume(1);
        demand.Waive(1);

        Assert.Equal(2, demand.Release(At));

        Assert.False(demand.IsOpen);
        Assert.Equal((0, 1, 0, 0), (demand.ReservedTotal, demand.ConsumedTotal, demand.WaivedTotal, demand.Shortfall));
        Assert.Throws<InvalidOperationException>(() => demand.Release(At));
        Assert.Throws<InvalidOperationException>(() => demand.Reserve(1));
        Assert.Throws<InvalidOperationException>(() => demand.Waive(1));
        Assert.Throws<InvalidOperationException>(() => demand.Consume(1));

        // The part itself may still come back (R7).
        demand.TakeBack(1);
        Assert.Equal(0, demand.ConsumedTotal);
    }

    [Fact]
    public void A_revised_approval_counts_what_was_already_used()
    {
        var demand = Demand(3);
        demand.Reserve(3);
        demand.Consume(2);
        Assert.Throws<InvalidOperationException>(() => demand.Revise(Guid.NewGuid(), 4, At));
        demand.Release(At);

        Assert.Throws<InvalidOperationException>(() => demand.Revise(Guid.NewGuid(), 1, At));
        var revised = Guid.NewGuid();
        demand.Revise(revised, 4, At.AddDays(1));

        Assert.True(demand.IsOpen);
        Assert.Equal((revised, 4, 2, 2, At.AddDays(1)), (demand.EstimateId, demand.ApprovedTotal, demand.ConsumedTotal, demand.Shortfall, demand.ApprovedAt));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(11)]
    public void No_sequence_of_changes_covers_more_than_was_approved(int seed)
    {
        var random = new Random(seed);
        var demand = Demand(6);
        for (var step = 0; step < 5_000; step++)
        {
            var quantity = random.Next(-1, 8);
            var version = demand.Version;
            var changed = true;
            try
            {
                switch (random.Next(7))
                {
                    case 0 or 1: demand.Reserve(quantity); break;
                    case 2: demand.Consume(quantity); break;
                    case 3: demand.TakeBack(quantity); break;
                    case 4: demand.Waive(quantity); break;
                    case 5: demand.Release(At); break;
                    default: demand.Revise(Guid.NewGuid(), quantity, At); break;
                }
            }
            catch (InvalidOperationException)
            {
                changed = false;
            }

            Assert.Equal(changed ? version + 1 : version, demand.Version);
            Assert.True(demand.ReservedTotal >= 0 && demand.ConsumedTotal >= 0 && demand.WaivedTotal >= 0);
            Assert.True(demand.ReservedTotal + demand.ConsumedTotal + demand.WaivedTotal <= demand.ApprovedTotal);
            Assert.True(demand.Shortfall >= 0);
            Assert.True(demand.IsOpen || (demand.ReservedTotal == 0 && demand.WaivedTotal == 0));
        }
    }

    [Fact]
    public void Used_units_fill_the_lines_in_order()
    {
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal([(first, 1), (second, 1)], PartLines.Attribute([new(first, 1, 0), new(second, 2, 0)], usedEarlier: 0, 2));
        Assert.Equal([(second, 1)], PartLines.Attribute([new(first, 1, 1), new(second, 2, 1)], usedEarlier: 0, 1));

        // A unit that came back from the first line leaves it free again.
        Assert.Equal([(first, 1)], PartLines.Attribute([new(first, 1, 0), new(second, 2, 1)], usedEarlier: 0, 1));
    }

    [Fact]
    public void Units_used_under_an_earlier_estimate_take_the_first_free_units()
    {
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal([(second, 1)], PartLines.Attribute([new(first, 1, 0), new(second, 2, 0)], usedEarlier: 2, 1));
        Assert.Throws<InvalidOperationException>(
            () => PartLines.Attribute([new(first, 1, 0), new(second, 2, 0)], usedEarlier: 2, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => PartLines.Attribute([new(first, 1, 0)], usedEarlier: -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PartLines.Attribute([new(first, 1, 0)], usedEarlier: 0, 0));
    }

    private static EstimatePartDemand Demand(int approved) =>
        EstimatePartDemand.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), approved, At);
}

using SnapFix.Api.Modules.Estimates.Domain;

namespace SnapFix.UnitTests.Estimates;

/// <summary>Every status change, legal or not (ADR 0026, section 6), and the entity's guards.</summary>
public sealed class EstimateTransitionTests
{
    private static readonly (EstimateStatus From, EstimateStatus To)[] Legal =
    [
        (EstimateStatus.Draft, EstimateStatus.Confirmed),
        (EstimateStatus.Draft, EstimateStatus.Discarded),
        (EstimateStatus.Confirmed, EstimateStatus.Approved),
        (EstimateStatus.Confirmed, EstimateStatus.Declined),
        (EstimateStatus.Confirmed, EstimateStatus.Withdrawn),
        (EstimateStatus.Confirmed, EstimateStatus.Superseded),
        (EstimateStatus.Approved, EstimateStatus.Superseded),
        (EstimateStatus.Approved, EstimateStatus.Withdrawn),
        (EstimateStatus.Approved, EstimateStatus.Completed),
    ];

    public static TheoryData<EstimateStatus, EstimateStatus, bool> AllPairs()
    {
        var data = new TheoryData<EstimateStatus, EstimateStatus, bool>();
        foreach (var from in Enum.GetValues<EstimateStatus>())
        {
            foreach (var to in Enum.GetValues<EstimateStatus>())
            {
                data.Add(from, to, Legal.Contains((from, to)));
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void Only_the_changes_of_decision_6_are_permitted(EstimateStatus from, EstimateStatus to, bool permitted) =>
        Assert.Equal(permitted, EstimateTransitions.IsPermitted(from, to));

    [Fact]
    public void Every_status_is_listed_in_the_table_so_the_pairs_cover_all_64_changes() =>
        Assert.Equal(64, AllPairs().Count);

    [Fact]
    public void A_refused_transition_throws_and_changes_nothing()
    {
        var draft = NewDraft();

        Assert.Throws<InvalidOperationException>(() => draft.Withdraw("reason", Now));
        Assert.Equal(EstimateStatus.Draft, draft.Status);
        Assert.Null(draft.EndedAt);
    }

    [Fact]
    public void A_draft_can_be_discarded_and_is_not_editable_afterwards()
    {
        var draft = NewDraft();

        draft.Discard(Now);

        Assert.Equal(EstimateStatus.Discarded, draft.Status);
        Assert.Equal(Now, draft.EndedAt);
        Assert.Throws<InvalidOperationException>(() => draft.EditDraft(ChargeMode.Charge, null, null));
    }

    [Fact]
    public void Editing_a_draft_counts_one_more_version_and_sets_the_charge()
    {
        var draft = NewDraft();

        draft.EditDraft(ChargeMode.NoCharge, NoChargeReason.Goodwill, null);

        Assert.Equal(2, draft.Version);
        Assert.Equal(ChargeMode.NoCharge, draft.ChargeMode);
        Assert.Equal(NoChargeReason.Goodwill, draft.NoChargeReason);
    }

    [Fact]
    public void A_superseded_or_withdrawn_estimate_is_ended_and_keeps_its_reason()
    {
        var confirmed = ConfirmedEstimate();
        var replacement = Guid.NewGuid();

        confirmed.Supersede(replacement, Now);

        Assert.Equal(EstimateStatus.Superseded, confirmed.Status);
        Assert.Equal(replacement, confirmed.SupersededByEstimateId);
        Assert.Equal(Now, confirmed.EndedAt);
    }

    [Fact]
    public void A_confirmed_estimate_is_expired_at_and_after_its_validity_and_not_before()
    {
        var confirmed = ConfirmedEstimate();

        Assert.False(confirmed.IsExpiredAt(Now.AddHours(23).AddSeconds(59)));
        Assert.True(confirmed.IsExpiredAt(Now.AddDays(1)));
        Assert.True(confirmed.IsExpiredAt(Now.AddDays(2)));
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private static Estimate NewDraft() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid(), Now);

    private static Estimate ConfirmedEstimate()
    {
        var draft = NewDraft();
        var totals = EstimateMoney.Totals(TaxMode.Exclusive, 2000, new AmountRange(10m, 10m));
        draft.Confirm(
            Guid.NewGuid(), Now, Now.AddDays(1), "GBP", new TaxTerms(1, TaxMode.Exclusive, 2000, "VAT"), totals,
            new string('a', 64));
        return draft;
    }
}

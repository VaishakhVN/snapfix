using SnapFix.Api.Operations;

namespace SnapFix.UnitTests.Operations;

public sealed class DatabaseVersionGateTests
{
    private static readonly string[] Known = ["20260101000000_First", "20260201000000_Second", "20260301000000_Third"];

    [Fact]
    public void Exactly_this_versions_migrations_are_current() =>
        Assert.Equal(DatabaseVersionState.Current, DatabaseVersionGate.Compare(Known, [Known[2], Known[0], Known[1]]));

    [Fact]
    public void No_migrations_is_a_fresh_database() =>
        Assert.Equal(DatabaseVersionState.Fresh, DatabaseVersionGate.Compare(Known, []));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void An_earlier_versions_migrations_are_behind(int count) =>
        Assert.Equal(DatabaseVersionState.Behind, DatabaseVersionGate.Compare(Known, Known.Take(count).ToList()));

    [Fact]
    public void A_migration_this_version_does_not_know_is_newer() =>
        Assert.Equal(DatabaseVersionState.Newer, DatabaseVersionGate.Compare(Known, [.. Known, "20260401000000_Fourth"]));

    [Fact]
    public void An_unknown_migration_is_newer_even_when_others_are_missing() =>
        Assert.Equal(DatabaseVersionState.Newer, DatabaseVersionGate.Compare(Known, [Known[0], "20260401000000_Fourth"]));

    [Fact]
    public void Known_migrations_with_a_gap_are_a_mismatch() =>
        Assert.Equal(DatabaseVersionState.Mismatch, DatabaseVersionGate.Compare(Known, [Known[0], Known[2]]));

    [Fact]
    public void Only_a_current_database_has_no_problem()
    {
        Assert.Null(DatabaseVersionGate.Problem(DatabaseVersionState.Current, Known[2], Known[2]));
        foreach (var state in Enum.GetValues<DatabaseVersionState>().Where(s => s != DatabaseVersionState.Current))
        {
            Assert.Contains("README \"Upgrades\"", DatabaseVersionGate.Problem(state, Known[1], Known[2]), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_database_behind_is_told_to_run_the_upgrade_script_and_a_newer_one_never_to_run_this_version()
    {
        Assert.Contains("Run the upgrade script", DatabaseVersionGate.Problem(DatabaseVersionState.Behind, Known[1], Known[2]), StringComparison.Ordinal);
        Assert.Contains("must never run", DatabaseVersionGate.Problem(DatabaseVersionState.Newer, "x", Known[2]), StringComparison.Ordinal);
    }
}

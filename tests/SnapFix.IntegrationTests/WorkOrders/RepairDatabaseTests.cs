using System.Globalization;
using Npgsql;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.WorkOrders;

/// <summary>The database's own rules for the repair records: append-only history and the shapes a row may take (ADR 0025).</summary>
public sealed class RepairDatabaseTests(IntegrationFixture fixture)
{
    /// <summary>check_violation: a CHECK constraint refused the row or the change.</summary>
    private const string CheckViolation = "23514";

    /// <summary>insufficient_privilege: the append-only trigger's code. A TRUNCATE the role may not run is refused with it too.</summary>
    private const string AppendOnly = "42501";

    [Theory]
    [InlineData("UPDATE work_order_events SET kind = kind")]
    [InlineData("DELETE FROM work_order_events")]
    [InlineData("TRUNCATE work_order_events")]
    [InlineData("UPDATE work_order_notes SET body = 'Changed'")]
    [InlineData("DELETE FROM work_order_notes")]
    [InlineData("TRUNCATE work_order_notes")]
    public async Task The_timeline_and_the_notes_are_append_only(string sql)
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        await WrittenNoteAsync(owner, work.Id, "General", "Append-only check.", work.Version);

        var error = await Assert.ThrowsAsync<PostgresException>(() => shop.SqlAsync(sql));
        Assert.Equal(AppendOnly, error.SqlState);
    }

    [Theory]
    [InlineData("work_order_events")]
    [InlineData("work_order_notes")]
    [InlineData("shop_pricing_terms_changes")]
    public async Task Each_append_only_table_has_a_statement_trigger_for_update_delete_and_truncate(string table)
    {
        // pg_trigger.tgtype bits: BEFORE 2, DELETE 8, UPDATE 16, TRUNCATE 32; a statement-level trigger has no ROW bit (1).
        // The application role holds no TRUNCATE grant, so the refusals above cannot show that the trigger covers TRUNCATE.
        const int required = 2 | 8 | 16 | 32;
        await using var connection = new NpgsqlConnection(fixture.AppConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT tgtype FROM pg_trigger WHERE tgrelid = to_regclass(@table) AND NOT tgisinternal", connection);
        command.Parameters.AddWithValue("table", table);

        var kinds = new List<short>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            kinds.Add(reader.GetInt16(0));
        }

        Assert.Contains(kinds, kind => (kind & required) == required && (kind & 1) == 0);
    }

    [Theory]
    [InlineData("UPDATE work_orders SET status = 'Lost' WHERE id = '{0}'")]
    [InlineData("UPDATE work_orders SET version = 0 WHERE id = '{0}'")]
    [InlineData("UPDATE work_orders SET status_version = 99 WHERE id = '{0}'")]
    [InlineData("UPDATE work_orders SET outcome = 'Repaired' WHERE id = '{0}'")]
    [InlineData("UPDATE work_orders SET collected_by_name = 'Ana', collected_at = now() WHERE id = '{0}'")]
    [InlineData("UPDATE work_orders SET status = 'Collected' WHERE id = '{0}'")]
    public async Task The_database_refuses_a_work_order_that_no_rule_allows(string sqlTemplate)
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);

        var error = await Assert.ThrowsAsync<PostgresException>(() => shop.SqlAsync(string.Format(CultureInfo.InvariantCulture, sqlTemplate, work.Id)));
        Assert.Equal(CheckViolation, error.SqlState);
    }

    [Fact]
    public async Task An_event_must_describe_the_change_it_records()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        var actor = await IdOfAsync(fixture, shop.Account.OwnerEmail);

        // A status change to the status it already has describes no change.
        var error = await Assert.ThrowsAsync<PostgresException>(() => shop.SqlAsync($"""
            INSERT INTO work_order_events (tenant_id, work_order_id, version, kind, from_status, to_status, actor_user_id, occurred_at)
            VALUES ('{shop.TenantId}', '{work.Id}', 50, 'StatusChanged', 'Intake', 'Intake', '{actor}', now())
            """));
        Assert.Equal(CheckViolation, error.SqlState);
    }

    [Fact]
    public async Task A_note_body_is_one_to_two_thousand_characters_and_a_note_comes_after_the_check_in()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var work = await CheckedInAsync(shop, owner);
        var author = await IdOfAsync(fixture, shop.Account.OwnerEmail);

        var emptyBody = await Assert.ThrowsAsync<PostgresException>(() => InsertNoteAsync(shop, work.Id, author, 50, string.Empty));
        Assert.Equal(CheckViolation, emptyBody.SqlState);

        // Version 1 is the check-in, which writes no note.
        var checkInVersion = await Assert.ThrowsAsync<PostgresException>(() => InsertNoteAsync(shop, work.Id, author, 1, "Fine"));
        Assert.Equal(CheckViolation, checkInVersion.SqlState);
    }

    private static Task InsertNoteAsync(BookingTests.BookingShop shop, Guid workOrder, Guid author, int version, string body) =>
        shop.SqlAsync($"""
            INSERT INTO work_order_notes (id, tenant_id, work_order_id, version, kind, body, author_user_id, created_at)
            VALUES ('{Guid.CreateVersion7()}', '{shop.TenantId}', '{workOrder}', {version}, 'General', '{body}', '{author}', now())
            """);
}

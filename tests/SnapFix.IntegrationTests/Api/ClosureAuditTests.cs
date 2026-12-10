using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Npgsql;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

/// <summary>Closure changes are Owner-only and each one is audited in its own transaction (ADR 0006, decision 10).</summary>
public sealed class ClosureAuditTests(IntegrationFixture fixture)
{
    private static readonly DateOnly Day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_owners_create_update_and_delete_each_write_one_audit_row_with_actor_time_and_values()
    {
        var (shop, owner) = await SignedInOwnerAsync();
        using var dispose = owner;
        var ownerId = await fixture.ReadAcrossShopsAsync("SELECT id::text FROM users WHERE email = @p", shop.OwnerEmail, Ct);
        var start = DateTimeOffset.UtcNow.AddSeconds(-5);

        var closure = await CreateAsync(owner, new(Day, Day.AddDays(1), null, null, "Holiday"));
        Assert.Equal(
            [$"Created|{closure.Id}|{ownerId}||||||-|{D(Day)}|{D(Day.AddDays(1))}|||Holiday"], await AuditAsync(shop));

        using (var put = await owner.Http.PutAsJsonAsync(
            $"/api/shop/closures/{closure.Id}", new UpdateClosureRequest(1, Day, Day, 600, 660, "Meeting"), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        }

        using (var delete = await owner.Http.DeleteAsync($"/api/shop/closures/{closure.Id}?version=2", Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        Assert.Equal(
            [
                $"Created|{closure.Id}|{ownerId}||||||-|{D(Day)}|{D(Day.AddDays(1))}|||Holiday",
                $"Updated|{closure.Id}|{ownerId}|{D(Day)}|{D(Day.AddDays(1))}|||Holiday|-|{D(Day)}|{D(Day)}|600|660|Meeting",
                $"Deleted|{closure.Id}|{ownerId}|{D(Day)}|{D(Day)}|600|660|Meeting|-|||||",
            ],
            await AuditAsync(shop));

        var times = (await fixture.ReadAsTenantAsync(
                shop.TenantId,
                "SELECT string_agg(to_char(occurred_at AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"'), ',' ORDER BY occurred_at) FROM closure_changes",
                Ct))
            .Split(',').Select(t => DateTimeOffset.Parse(t, CultureInfo.InvariantCulture)).ToList();
        Assert.All(times, t => Assert.InRange(t, start, DateTimeOffset.UtcNow.AddSeconds(5)));
    }

    [Fact]
    public async Task Staff_get_403_on_every_closure_write_and_nothing_is_changed_or_audited()
    {
        var (shop, owner) = await SignedInOwnerAsync();
        using var dispose = owner;
        var closure = await CreateAsync(owner, new(Day, Day, null, null, null));
        using var staff = fixture.Api.CreateApiClient();
        await staff.SignInAsync(await shop.AddStaffAsync(fixture.Api.Services), TestShop.DefaultPassword, Ct);
        var closuresBefore = await StoredAsync(shop);
        var auditBefore = await AuditAsync(shop);

        using var post = await staff.Http.PostAsJsonAsync("/api/shop/closures", new CreateClosureRequest(Day, Day, 600, 660, null), Ct);
        using var put = await staff.Http.PutAsJsonAsync(
            $"/api/shop/closures/{closure.Id}", new UpdateClosureRequest(1, Day, Day, 600, 660, null), Ct);
        using var delete = await staff.Http.DeleteAsync($"/api/shop/closures/{closure.Id}?version=1", Ct);

        Assert.Equal(
            [HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden],
            [post.StatusCode, put.StatusCode, delete.StatusCode]);
        Assert.Equal(closuresBefore, await StoredAsync(shop));
        Assert.Equal(auditBefore, await AuditAsync(shop));
        Assert.Single(auditBefore);
    }

    [Fact]
    public async Task A_stale_or_invalid_change_writes_no_audit_row()
    {
        var (shop, owner) = await SignedInOwnerAsync();
        using var dispose = owner;
        var closure = await CreateAsync(owner, new(Day, Day, null, null, null));
        var auditBefore = await AuditAsync(shop);

        using var invalidCreate = await owner.Http.PostAsJsonAsync(
            "/api/shop/closures", new CreateClosureRequest(Day, Day.AddDays(-1), null, null, null), Ct);
        using var invalidEdit = await owner.Http.PutAsJsonAsync(
            $"/api/shop/closures/{closure.Id}", new UpdateClosureRequest(1, Day, Day, 700, 600, null), Ct);
        using var staleEdit = await owner.Http.PutAsJsonAsync(
            $"/api/shop/closures/{closure.Id}", new UpdateClosureRequest(5, Day, Day, 600, 660, null), Ct);
        using var staleDelete = await owner.Http.DeleteAsync($"/api/shop/closures/{closure.Id}?version=5", Ct);
        using var missingDelete = await owner.Http.DeleteAsync($"/api/shop/closures/{Guid.NewGuid()}?version=1", Ct);

        Assert.Equal(
            [HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.Conflict, HttpStatusCode.Conflict, HttpStatusCode.NotFound],
            [invalidCreate.StatusCode, invalidEdit.StatusCode, staleEdit.StatusCode, staleDelete.StatusCode, missingDelete.StatusCode]);
        Assert.Equal(auditBefore, await AuditAsync(shop));
    }

    [Theory]
    [InlineData("UPDATE closure_changes SET after_reason = 'changed'")]
    [InlineData("DELETE FROM closure_changes")]
    [InlineData("TRUNCATE closure_changes")]
    public async Task The_audit_is_append_only(string sql)
    {
        var (shop, owner) = await SignedInOwnerAsync();
        using var dispose = owner;
        await CreateAsync(owner, new(Day, Day, null, null, "Kept"));
        await using var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);

        var error = await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(sql, Ct));

        Assert.True(
            error.SqlState == PostgresErrorCodes.InsufficientPrivilege,
            $"Expected insufficient_privilege, got {error.SqlState}");
    }

    [Fact]
    public async Task Another_shops_audit_rows_are_not_visible_and_cannot_be_written()
    {
        var (shopA, ownerA) = await SignedInOwnerAsync();
        using var dispose = ownerA;
        var shopB = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await CreateAsync(ownerA, new(Day, Day, null, null, "A only"));

        Assert.Single(await AuditAsync(shopA));
        Assert.Empty(await AuditAsync(shopB));
        Assert.Equal("0", await fixture.ReadAsTenantAsync(
            shopB.TenantId, $"SELECT count(*)::text FROM closure_changes WHERE tenant_id = '{shopA.TenantId}'", Ct));

        await using var connection = await fixture.OpenTenantTransactionAsync(shopA.TenantId, Ct);
        var error = await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(
            "INSERT INTO closure_changes (tenant_id, id, closure_id, action, actor_user_id, occurred_at, after_first_date, after_last_date) "
            + $"VALUES ('{shopB.TenantId}', gen_random_uuid(), gen_random_uuid(), 'Created', gen_random_uuid(), now(), '2026-06-01', '2026-06-01')",
            Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    // --- Helpers ---

    private static string D(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task<(TestShop Shop, ApiClient Client)> SignedInOwnerAsync()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var client = fixture.Api.CreateApiClient();
        await client.SignInAsync(shop, Ct);
        return (shop, client);
    }

    private static async Task<ClosureResponse> CreateAsync(ApiClient client, CreateClosureRequest request)
    {
        using var response = await client.Http.PostAsJsonAsync("/api/shop/closures", request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ClosureResponse>(Ct))!;
    }

    /// <summary>The shop's audit, oldest first, as action|closure|actor|before...|-|after..., read past the API.</summary>
    private async Task<string[]> AuditAsync(TestShop shop)
    {
        var text = await fixture.ReadAsTenantAsync(
            shop.TenantId,
            """
            SELECT COALESCE(string_agg(concat_ws('|', action, closure_id, actor_user_id,
                COALESCE(before_first_date::text, ''), COALESCE(before_last_date::text, ''),
                COALESCE(before_start_minute::text, ''), COALESCE(before_end_minute::text, ''), COALESCE(before_reason, ''),
                '-',
                COALESCE(after_first_date::text, ''), COALESCE(after_last_date::text, ''),
                COALESCE(after_start_minute::text, ''), COALESCE(after_end_minute::text, ''), COALESCE(after_reason, '')),
                E'\n' ORDER BY occurred_at, id), '')
            FROM closure_changes
            """,
            Ct);
        return text.Length == 0 ? [] : text.Split('\n');
    }

    private Task<string> StoredAsync(TestShop shop) => fixture.ReadAsTenantAsync(
        shop.TenantId, "SELECT COALESCE(string_agg(to_jsonb(c)::text, ',' ORDER BY id), 'none') FROM closures c", Ct);
}

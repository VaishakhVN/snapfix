using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using NodaTime;
using Npgsql;
using SnapFix.Api.Modules.Scheduling.Domain;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

public sealed class ClosureTests(IntegrationFixture fixture)
{
    private const string StaleEdit = "urn:snapfix:problem:stale-edit";

    /// <summary>A Monday a few weeks ahead: the list shows only closures of the last 90 days and later (ADR 0021).</summary>
    private static readonly DateOnly Monday = NextMonday(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(21));
    private static readonly CreateClosureRequest Holiday = new(Monday, Monday.AddDays(3), null, null, "  Holiday ");
    private static readonly CreateClosureRequest Lunch = new(Monday, Monday, 730, 785, null);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- Saving and reading ---

    [Fact]
    public async Task Closures_are_read_back_exactly_as_entered_earliest_first()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;
        Assert.Empty(await ListAsync(client));

        var holiday = await CreateAsync(client, Holiday with { FirstDate = Monday.AddDays(1) });
        var lunch = await CreateAsync(client, Lunch);
        var lateNight = await CreateAsync(client, Lunch with { StartMinute = 1439, EndMinute = 1440 });

        Assert.Equal((1, "Holiday"), (holiday.Version, holiday.Reason));
        Assert.Equal(
            new ClosureResponse(lunch.Id, 1, Monday, Monday, 730, 785, null), lunch); // 12:10-13:05, to the minute
        Assert.Equal([lunch, lateNight, holiday], await ListAsync(client));
    }

    [Fact]
    public async Task Overlapping_closures_are_independent_and_deleting_one_leaves_the_other_intact()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var early = await CreateAsync(client, new(Monday, Monday, 540, 630, "Delivery"));   // 09:00-10:30
        var late = await CreateAsync(client, new(Monday, Monday, 600, 660, "Staff meeting")); // 10:00-11:00
        Assert.Equal([early, late], await ListAsync(client)); // two records, not one merged 09:00-11:00

        // Open 09:00-12:00, 30-minute service: together they close 09:00-11:00.
        Assert.Equal(["11:00", "11:15", "11:30"], StartsWith(await ListAsync(client)));

        using var deleted = await DeleteAsync(client, early.Id, early.Version);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal([new ClosureResponse(late.Id, 1, Monday, Monday, 600, 660, "Staff meeting")], await ListAsync(client));
        Assert.Equal(
            ["09:00", "09:15", "09:30", "11:00", "11:15", "11:30"], StartsWith(await ListAsync(client)));
    }

    [Fact]
    public async Task Identical_closures_are_separate_records()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var first = await CreateAsync(client, Lunch);
        var second = await CreateAsync(client, Lunch);

        (await DeleteAsync(client, first.Id, 1)).EnsureSuccessStatusCode();

        Assert.Equal([second], await ListAsync(client));
    }

    [Fact]
    public async Task Editing_replaces_every_field_of_one_closure_and_advances_only_its_version()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var edited = await CreateAsync(client, Lunch);
        var untouched = await CreateAsync(client, Holiday);

        using var response = await PutAsync(client, edited.Id, Edit(edited, 1) with
        {
            FirstDate = Monday.AddDays(10),
            LastDate = Monday.AddDays(11),
            StartMinute = null,
            EndMinute = null,
            Reason = " Moved ",
        });

        var expected = new ClosureResponse(edited.Id, 2, Monday.AddDays(10), Monday.AddDays(11), null, null, "Moved");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, await response.Content.ReadFromJsonAsync<ClosureResponse>(Ct));
        Assert.Equal([untouched, expected], await ListAsync(client));
    }

    [Fact]
    public async Task A_closure_covers_up_to_366_dates_and_may_fall_outside_opening_hours()
    {
        var (_, client) = await SignedInOwnerAsync(); // this shop has no opening hours at all
        using var dispose = client;

        var longest = await CreateAsync(client, Holiday with { LastDate = Monday.AddDays(365) });

        Assert.Equal([longest], await ListAsync(client));
    }

    // --- Who may write ---

    [Fact]
    public async Task Staff_can_read_but_get_403_on_every_write_and_nothing_changes()
    {
        var (shop, owner) = await SignedInOwnerAsync();
        using var dispose = owner;
        var closure = await CreateAsync(owner, Holiday);
        using var staff = fixture.Api.CreateApiClient();
        await staff.SignInAsync(await shop.AddStaffAsync(fixture.Api.Services), TestShop.DefaultPassword, Ct);
        var before = await StoredAsync(shop);

        // The client holds a valid antiforgery token, so only authorization can refuse these.
        await AssertEveryWriteAsync(staff, closure, HttpStatusCode.Forbidden);

        Assert.Equal(before, await StoredAsync(shop));
        Assert.Equal([closure], await ListAsync(staff));
    }

    [Fact]
    public async Task Anonymous_requests_get_401_and_nothing_changes()
    {
        var (shop, owner) = await SignedInOwnerAsync();
        using var dispose = owner;
        var closure = await CreateAsync(owner, Holiday);
        using var anonymous = fixture.Api.CreateApiClient();
        await anonymous.RefreshAntiforgeryTokenAsync(Ct);
        var before = await StoredAsync(shop);

        await AssertEveryWriteAsync(anonymous, closure, HttpStatusCode.Unauthorized);
        using var list = await anonymous.Http.GetAsync("/api/shop/closures", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        Assert.Equal(before, await StoredAsync(shop));
    }

    [Fact]
    public async Task An_owner_without_an_antiforgery_token_is_refused_and_nothing_changes()
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var closure = await CreateAsync(client, Holiday);
        client.RemoveAntiforgeryToken();
        var before = await StoredAsync(shop);

        await AssertEveryWriteAsync(client, closure, HttpStatusCode.BadRequest);

        Assert.Equal(before, await StoredAsync(shop));
    }

    // --- Whose data ---

    [Fact]
    public async Task Another_shops_closure_cannot_be_seen_edited_or_deleted_and_looks_like_it_does_not_exist()
    {
        var (_, ownerA) = await SignedInOwnerAsync();
        var (shopB, ownerB) = await SignedInOwnerAsync();
        using var disposeA = ownerA;
        using var disposeB = ownerB;
        var closureA = await CreateAsync(ownerA, Lunch); // so "has closures" cannot stand in for "has this closure"
        var closureB = await CreateAsync(ownerB, Holiday);
        var before = await StoredAsync(shopB);

        using var put = await PutAsync(ownerA, closureB.Id, Edit(closureB, 1) with { Reason = "Written by A" });
        using var delete = await DeleteAsync(ownerA, closureB.Id, 1);
        using var unknown = await DeleteAsync(ownerA, Guid.NewGuid(), 1);

        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal(await ComparableProblemAsync(unknown), await ComparableProblemAsync(delete));
        Assert.Equal([closureA], await ListAsync(ownerA));
        Assert.Equal(before, await StoredAsync(shopB));
        Assert.Equal([closureB], await ListAsync(ownerB));
    }

    [Fact]
    public async Task A_new_closure_belongs_to_the_signed_in_shop_even_when_naming_another()
    {
        var (_, ownerA) = await SignedInOwnerAsync();
        var (shopB, ownerB) = await SignedInOwnerAsync();
        using var disposeA = ownerA;
        using var disposeB = ownerB;

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/shop/closures?tenantId={shopB.TenantId}");
        request.Headers.Add("X-Tenant-Id", shopB.TenantId.ToString());
        request.Content = JsonContent.Create(new
        {
            tenantId = shopB.TenantId,
            firstDate = Monday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            lastDate = Monday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            startMinute = (int?)null,
            endMinute = (int?)null,
            reason = (string?)null,
        });
        using var response = await ownerA.Http.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Single(await ListAsync(ownerA));
        Assert.Empty(await ListAsync(ownerB));
    }

    [Fact]
    public async Task The_database_rejects_a_closure_for_another_shop()
    {
        var shopA = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var shopB = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await using var connection = await fixture.OpenTenantTransactionAsync(shopA.TenantId, Ct);

        var error = await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(
            Insert(shopB, "'2026-06-01', '2026-06-01', NULL, NULL, 1"), Ct));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    // --- Versions ---

    [Fact]
    public async Task Two_tabs_with_the_same_version_the_second_edit_or_delete_is_stale()
    {
        var (shop, firstTab) = await SignedInOwnerAsync();
        using var dispose = firstTab;
        using var secondTab = fixture.Api.CreateApiClient();
        await secondTab.SignInAsync(shop, Ct);
        var closure = await CreateAsync(firstTab, Lunch);

        using var first = await PutAsync(firstTab, closure.Id, Edit(closure, 1) with { EndMinute = 800 });
        using var staleEdit = await PutAsync(secondTab, closure.Id, Edit(closure, 1) with { EndMinute = 900 });
        using var staleDelete = await DeleteAsync(secondTab, closure.Id, 1);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await AssertStaleAsync(staleEdit);
        await AssertStaleAsync(staleDelete);
        Assert.Equal([closure with { Version = 2, EndMinute = 800 }], await ListAsync(secondTab));
    }

    [Fact]
    public async Task Editing_or_deleting_a_closure_that_was_deleted_elsewhere_gives_404()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var closure = await CreateAsync(client, Lunch);
        var other = await CreateAsync(client, Holiday);
        (await DeleteAsync(client, closure.Id, 1)).EnsureSuccessStatusCode();

        using var edit = await PutAsync(client, closure.Id, Edit(closure, 1));
        using var delete = await DeleteAsync(client, closure.Id, 1);

        Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal([other], await ListAsync(client));
    }

    [Theory]
    [InlineData("UPDATE closures SET version = version + 1", true, HttpStatusCode.Conflict, HttpStatusCode.Conflict)]
    [InlineData("UPDATE closures SET version = version + 1", false, HttpStatusCode.OK, HttpStatusCode.NoContent)]
    [InlineData("DELETE FROM closures", true, HttpStatusCode.NotFound, HttpStatusCode.NotFound)]
    [InlineData("DELETE FROM closures", false, HttpStatusCode.OK, HttpStatusCode.NoContent)]
    public async Task A_write_that_waited_for_another_sees_only_what_committed(
        string competing, bool commit, HttpStatusCode editResult, HttpStatusCode deleteResult)
    {
        foreach (var (isEdit, expected) in new[] { (true, editResult), (false, deleteResult) })
        {
            var (shop, client) = await SignedInOwnerAsync();
            using var dispose = client;
            var closure = await CreateAsync(client, Lunch);
            await using var other = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
            await other.ExecuteAsync(competing, Ct);

            var request = isEdit ? PutAsync(client, closure.Id, Edit(closure, 1)) : DeleteAsync(client, closure.Id, 1);
            await fixture.WaitUntilBlockedByAsync(other, request, Ct);
            await other.ExecuteAsync(commit ? "COMMIT" : "ROLLBACK", Ct);

            using var response = await request;
            Assert.Equal(expected, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("?version=")]
    [InlineData("?version=0")]
    [InlineData("?version=-1")]
    [InlineData("?version=abc")]
    [InlineData("?version=1.5")]
    [InlineData("?version=99999999999")]
    public async Task Deleting_with_a_missing_or_invalid_version_gives_400_and_nothing_changes(string query)
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var closure = await CreateAsync(client, Lunch);
        var before = await StoredAsync(shop);

        using var response = await client.Http.DeleteAsync($"/api/shop/closures/{closure.Id}{query}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(before, await StoredAsync(shop));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("null")]
    [InlineData("\"1\"")]
    [InlineData(null)]
    public async Task Editing_with_a_missing_or_invalid_version_gives_400_and_nothing_changes(string? version)
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var closure = await CreateAsync(client, Lunch);
        var before = await StoredAsync(shop);

        using var content = Json(Body("version", version));
        using var response = await client.Http.PutAsync($"/api/shop/closures/{closure.Id}", content, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await StoredAsync(shop));
    }

    // --- Input ---

    [Theory]
    [InlineData("2026-06-02", "2026-06-01", null, null, "lastDate")]  // reversed
    [InlineData("2026-06-01", "2027-06-02", null, null, "lastDate")]  // 367 dates
    [InlineData("2026-06-01", "2026-06-02", 60, 120, "lastDate")]     // partial over two dates
    [InlineData("0001-01-01", "0001-01-01", null, null, "lastDate")]  // PostgreSQL would store -infinity
    [InlineData("9999-12-31", "9999-12-31", null, null, "lastDate")]  // PostgreSQL would store infinity
    [InlineData("2026-06-01", "2026-06-01", 60, null, "endMinute")]
    [InlineData("2026-06-01", "2026-06-01", null, 60, "endMinute")]
    [InlineData("2026-06-01", "2026-06-01", 60, 60, "endMinute")]
    [InlineData("2026-06-01", "2026-06-01", 120, 60, "endMinute")]
    [InlineData("2026-06-01", "2026-06-01", -1, 60, "endMinute")]
    [InlineData("2026-06-01", "2026-06-01", 0, 1441, "endMinute")]
    [InlineData("2026-06-01", "2026-06-01", 1440, 1440, "endMinute")] // 24:00 as a start
    public async Task Invalid_closures_are_rejected_on_create_and_edit_and_nothing_changes(
        string first, string last, int? start, int? end, string field)
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var existing = await CreateAsync(client, Lunch);
        var before = await StoredAsync(shop);
        var invalid = new CreateClosureRequest(
            DateOnly.Parse(first, null), DateOnly.Parse(last, null), start, end, null);

        using var post = await client.Http.PostAsJsonAsync("/api/shop/closures", invalid, Ct);
        using var put = await PutAsync(client, existing.Id, new UpdateClosureRequest(
            1, invalid.FirstDate, invalid.LastDate, start, end, null));

        foreach (var response in new[] { post, put })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct);
            Assert.Equal([field], problem!.Errors.Keys);
        }

        Assert.Equal(before, await StoredAsync(shop));
    }

    [Fact]
    public async Task Reasons_are_limited_to_200_characters_without_control_characters_and_blank_means_none()
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;

        Assert.Null((await CreateAsync(client, Lunch with { Reason = "   " })).Reason);
        Assert.Equal(200, (await CreateAsync(client, Lunch with { Reason = new string('x', 200) })).Reason!.Length);
        foreach (var reason in new[] { new string('x', 201), "a\0b", "two\nlines" })
        {
            using var response = await client.Http.PostAsJsonAsync("/api/shop/closures", Lunch with { Reason = reason }, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Theory]
    [InlineData(null)] // left out
    [InlineData("null")]
    public async Task The_reason_is_optional_and_a_full_replacement_without_one_removes_it(string? json)
    {
        var (_, client) = await SignedInOwnerAsync();
        using var dispose = client;
        using var createContent = Json(Body("reason", json));
        using var created = await client.Http.PostAsync("/api/shop/closures", createContent, Ct);
        var existing = await CreateAsync(client, Holiday);
        Assert.Equal("Holiday", existing.Reason);

        using var editContent = Json(Body("reason", json));
        using var edited = await client.Http.PutAsync($"/api/shop/closures/{existing.Id}", editContent, Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.All(await ListAsync(client), c => Assert.Null(c.Reason));
        Assert.Equal(2, (await ListAsync(client)).Count);
    }

    [Theory]
    [InlineData("firstDate", null)]
    [InlineData("lastDate", null)]
    [InlineData("startMinute", null)] // leaving minutes out must not silently mean "all day"
    [InlineData("endMinute", null)]
    [InlineData("firstDate", "\"2026-02-30\"")]
    [InlineData("firstDate", "\"01/06/2026\"")]
    [InlineData("firstDate", "\"2026-06-01T10:00:00Z\"")]
    [InlineData("startMinute", "\"60\"")]
    [InlineData("startMinute", "1.5")]
    public async Task Missing_or_malformed_fields_give_400_on_create_and_edit(string field, string? json)
    {
        var (shop, client) = await SignedInOwnerAsync();
        using var dispose = client;
        var existing = await CreateAsync(client, Holiday);
        var before = await StoredAsync(shop);

        using var createContent = Json(Body(field, json));
        using var post = await client.Http.PostAsync("/api/shop/closures", createContent, Ct);
        using var editContent = Json(Body(field, json));
        using var put = await client.Http.PutAsync($"/api/shop/closures/{existing.Id}", editContent, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, post.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.Equal(before, await StoredAsync(shop));
    }

    [Theory]
    [InlineData("'2026-06-02', '2026-06-01', NULL, NULL, 1", "ck_closures_dates")]
    [InlineData("'2026-06-01', '2027-06-02', NULL, NULL, 1", "ck_closures_dates")]
    [InlineData("'2026-06-01', '2026-06-02', 0, 60, 1", "ck_closures_minutes")]
    [InlineData("'2026-06-01', '2026-06-01', 0, NULL, 1", "ck_closures_minutes")]
    [InlineData("'2026-06-01', '2026-06-01', NULL, 60, 1", "ck_closures_minutes")]
    [InlineData("'2026-06-01', '2026-06-01', 1440, 1440, 1", "ck_closures_minutes")]
    [InlineData("'2026-06-01', '2026-06-01', 60, 60, 1", "ck_closures_minutes")]
    [InlineData("'2026-06-01', '2026-06-01', NULL, NULL, 0", "ck_closures_version")]
    public async Task The_database_rejects_invalid_single_rows(string values, string constraint)
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await using var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);

        var error = await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(Insert(shop, values), Ct));

        Assert.Equal(constraint, error.ConstraintName);
    }

    // --- Helpers ---

    private static async Task AssertEveryWriteAsync(ApiClient client, ClosureResponse closure, HttpStatusCode expected)
    {
        using var post = await client.Http.PostAsJsonAsync("/api/shop/closures", Lunch, Ct);
        using var put = await PutAsync(client, closure.Id, Edit(closure, closure.Version));
        using var delete = await DeleteAsync(client, closure.Id, closure.Version);

        Assert.Equal([expected, expected, expected], [post.StatusCode, put.StatusCode, delete.StatusCode]);
    }

    private static DateOnly NextMonday(DateOnly from) => from.AddDays(((int)DayOfWeek.Monday - (int)from.DayOfWeek + 7) % 7);

    /// <summary>Feeds the closures as read from the API to the real generator.</summary>
    private static string[] StartsWith(IEnumerable<ClosureResponse> closures)
    {
        var date = LocalDate.FromDateOnly(Monday);
        var slots = SlotGenerator.Generate(new SlotRequest
        {
            Zone = DateTimeZone.Utc,
            Hours = WeeklyHours.Create([new OpeningPeriod(IsoDayOfWeek.Monday, 540, 720)]),
            Closures = [.. closures.Select(c => Closure.Partial(LocalDate.FromDateOnly(c.FirstDate), c.StartMinute!.Value, c.EndMinute!.Value))],
            ServiceMinutes = 30,
            Capacity = 1,
            Occupied = [],
            Now = date.PlusDays(-1).AtMidnight().InUtc().ToInstant(),
            From = date,
            To = date,
            Policy = SlotPolicy.Default,
        });
        return [.. slots.Select(s => s.Start.TimeOfDay.ToString("HH:mm", null))];
    }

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

    private static UpdateClosureRequest Edit(ClosureResponse closure, int version) =>
        new(version, closure.FirstDate, closure.LastDate, closure.StartMinute, closure.EndMinute, closure.Reason);

    private static Task<HttpResponseMessage> PutAsync(ApiClient client, Guid id, UpdateClosureRequest request) =>
        client.Http.PutAsJsonAsync($"/api/shop/closures/{id}", request, Ct);

    private static Task<HttpResponseMessage> DeleteAsync(ApiClient client, Guid id, int version) =>
        client.Http.DeleteAsync($"/api/shop/closures/{id}?version={version}", Ct);

    private static async Task<List<ClosureResponse>> ListAsync(ApiClient client) =>
        (await client.Http.GetFromJsonAsync<List<ClosureResponse>>("/api/shop/closures", Ct))!;

    private static async Task AssertStaleAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(StaleEdit, (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!.Type);
    }

    private static async Task<(int?, string?, string?, string?)> ComparableProblemAsync(HttpResponseMessage response)
    {
        var problem = (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!;
        return (problem.Status, problem.Type, problem.Title, problem.Detail);
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    /// <summary>A valid body with one field replaced by raw JSON, or left out when it is null.</summary>
    private static string Body(string field, string? json)
    {
        var fields = new Dictionary<string, string?>
        {
            ["version"] = "1",
            ["firstDate"] = $"\"{Monday:yyyy-MM-dd}\"",
            ["lastDate"] = $"\"{Monday:yyyy-MM-dd}\"",
            ["startMinute"] = "null",
            ["endMinute"] = "null",
            ["reason"] = "null",
            [field] = json,
        };
        return "{" + string.Join(",", fields.Where(f => f.Value is not null).Select(f => $"\"{f.Key}\":{f.Value}")) + "}";
    }

    private static string Insert(TestShop shop, string values) =>
        "INSERT INTO closures (tenant_id, id, first_date, last_date, start_minute, end_minute, version) "
        + $"VALUES ('{shop.TenantId}', gen_random_uuid(), {values})";

    /// <summary>Every stored closure of the shop, read past the API.</summary>
    private Task<string> StoredAsync(TestShop shop) => fixture.ReadAsTenantAsync(
        shop.TenantId, "SELECT COALESCE(string_agg(to_jsonb(c)::text, ',' ORDER BY id), 'none') FROM closures c", Ct);
}

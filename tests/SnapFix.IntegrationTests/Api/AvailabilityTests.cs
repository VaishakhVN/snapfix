using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NodaTime;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

/// <summary>
/// The whole path: configuration saved through the real HTTP endpoints, then the availability
/// calculated from it. Only the clock is replaced.
/// </summary>
public sealed class AvailabilityTests(IntegrationFixture fixture)
{
    private const string Chicago = "America/Chicago";
    private const string ShopConfiguration = "urn:snapfix:problem:shop-configuration";

    /// <summary>Monday 1 June 2026, 07:00 in Chicago.</summary>
    private static readonly Instant Monday7Am = Instant.FromUtc(2026, 6, 1, 12, 0);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- The path from configuration to availability ---

    [Fact]
    public async Task Configuration_saved_over_http_gives_exactly_the_expected_slots()
    {
        await using var app = StartApp(Monday7Am);
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;

        // Nothing is set up behind the API: profile, hours, service and closure all go through it.
        await PutProfileAsync(owner, Chicago, version: 1);
        await PutHoursAsync(owner, 1, new(1, 540, 720), new(1, 780, 870), new(2, 540, 600)); // Mon 9-12, 13-14:30; Tue 9-10
        var service = await CreateServiceAsync(owner, minutes: 45);
        await CreateClosureAsync(owner, new(new(2026, 6, 1), new(2026, 6, 1), 650, 670, "Private note")); // 10:50-11:10

        var availability = await GetAsync(owner, $"serviceId={service}&from=2026-06-01&to=2026-06-02");

        Assert.Equal(service, availability.ServiceId);
        Assert.Equal(Chicago, availability.TimeZone);
        Assert.Equal(
            [
                "2026-06-01T09:00:00-05:00/2026-06-01T09:45:00-05:00", // two hours' notice from 07:00, inclusive
                "2026-06-01T09:15:00-05:00/2026-06-01T10:00:00-05:00",
                "2026-06-01T09:30:00-05:00/2026-06-01T10:15:00-05:00",
                "2026-06-01T09:45:00-05:00/2026-06-01T10:30:00-05:00",
                "2026-06-01T10:00:00-05:00/2026-06-01T10:45:00-05:00", // 10:15 would run into the closure
                "2026-06-01T11:15:00-05:00/2026-06-01T12:00:00-05:00", // ends exactly at the lunch break
                "2026-06-01T13:00:00-05:00/2026-06-01T13:45:00-05:00",
                "2026-06-01T13:15:00-05:00/2026-06-01T14:00:00-05:00",
                "2026-06-01T13:30:00-05:00/2026-06-01T14:15:00-05:00",
                "2026-06-01T13:45:00-05:00/2026-06-01T14:30:00-05:00",
                "2026-06-02T09:00:00-05:00/2026-06-02T09:45:00-05:00",
                "2026-06-02T09:15:00-05:00/2026-06-02T10:00:00-05:00",
            ],
            Text(availability));
    }

    [Fact]
    public async Task Each_later_configuration_change_is_reflected()
    {
        await using var app = StartApp(Monday7Am);
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        await PutProfileAsync(owner, Chicago, version: 1);
        var service = await CreateServiceAsync(owner, minutes: 60);
        var query = $"serviceId={service}&from=2026-06-01&to=2026-06-01";
        Assert.Empty((await GetAsync(owner, query)).Slots); // no hours yet

        await PutHoursAsync(owner, 1, new WeeklyPeriod(1, 600, 675));
        Assert.Equal(["10:00", "10:15"], Starts(await GetAsync(owner, query)));

        var closure = await CreateClosureAsync(owner, new(new(2026, 6, 1), new(2026, 6, 1), null, null));
        Assert.Empty((await GetAsync(owner, query)).Slots);

        (await owner.Http.DeleteAsync($"/api/shop/closures/{closure.Id}?version=1", Ct)).EnsureSuccessStatusCode();
        (await owner.Http.PutAsJsonAsync(
            $"/api/shop/services/{service}", new UpdateServiceRequest(1, "Repair", 75, null, null), Ct)).EnsureSuccessStatusCode();
        Assert.Equal(["10:00"], Starts(await GetAsync(owner, query)));

        (await owner.Http.PutAsJsonAsync(
            $"/api/shop/services/{service}", new UpdateServiceRequest(2, "Repair", 76, null, null), Ct)).EnsureSuccessStatusCode();
        Assert.Empty((await GetAsync(owner, query)).Slots); // longer than every period
    }

    [Fact]
    public async Task After_a_time_zone_change_hours_and_closures_are_unchanged_and_availability_follows_the_new_zone()
    {
        await using var app = StartApp(Instant.FromUtc(2026, 5, 31, 12, 0));
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        await PutProfileAsync(owner, Chicago, version: 1);
        await PutHoursAsync(owner, 1, new WeeklyPeriod(1, 540, 600));
        await CreateClosureAsync(owner, new(new(2026, 6, 1), new(2026, 6, 1), 540, 570));
        var service = await CreateServiceAsync(owner, minutes: 30);
        var query = $"serviceId={service}&from=2026-06-01&to=2026-06-01";
        Assert.Equal(["2026-06-01T09:30:00-05:00/2026-06-01T10:00:00-05:00"], Text(await GetAsync(owner, query)));
        var hours = await owner.Http.GetStringAsync("/api/shop/hours", Ct);
        var closures = await owner.Http.GetStringAsync("/api/shop/closures", Ct);

        await PutProfileAsync(owner, "Asia/Tokyo", version: 2);

        Assert.Equal(hours, await owner.Http.GetStringAsync("/api/shop/hours", Ct));
        Assert.Equal(closures, await owner.Http.GetStringAsync("/api/shop/closures", Ct));
        var moved = await GetAsync(owner, query);
        Assert.Equal("Asia/Tokyo", moved.TimeZone);
        Assert.Equal(["2026-06-01T09:30:00+09:00/2026-06-01T10:00:00+09:00"], Text(moved));
    }

    [Fact]
    public async Task Offsets_come_from_the_server_and_tell_repeated_times_apart()
    {
        await using var app = StartApp(Instant.FromUtc(2026, 10, 31, 12, 0));
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        await PutProfileAsync(owner, Chicago, version: 1);
        await PutHoursAsync(owner, 1, new WeeklyPeriod(7, 60, 120)); // Sunday 01:00-02:00, which repeats on 1 November
        var service = await CreateServiceAsync(owner, minutes: 60);

        var availability = await GetAsync(owner, $"serviceId={service}&from=2026-11-01&to=2026-11-01");

        Assert.Equal(
            [
                "2026-11-01T01:00:00-05:00/2026-11-01T01:00:00-06:00",
                "2026-11-01T01:15:00-05:00/2026-11-01T01:15:00-06:00",
                "2026-11-01T01:30:00-05:00/2026-11-01T01:30:00-06:00",
                "2026-11-01T01:45:00-05:00/2026-11-01T01:45:00-06:00",
                "2026-11-01T01:00:00-06:00/2026-11-01T02:00:00-06:00",
            ],
            Text(availability));
    }

    [Theory]
    [InlineData("UTC", "+00:00")]
    [InlineData("Asia/Kolkata", "+05:30")]
    public async Task Whole_and_fractional_hour_zones_keep_their_offset(string zone, string offset)
    {
        await using var app = StartApp(Instant.FromUtc(2026, 5, 30, 0, 0));
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        await PutProfileAsync(owner, zone, version: 1);
        await PutHoursAsync(owner, 1, new WeeklyPeriod(1, 540, 570));
        var service = await CreateServiceAsync(owner, minutes: 30);

        var availability = await GetAsync(owner, $"serviceId={service}&from=2026-06-01&to=2026-06-01");

        Assert.Equal([$"2026-06-01T09:00:00{offset}/2026-06-01T09:30:00{offset}"], Text(availability));
    }

    // --- Ambiguous local times ---

    [Fact]
    public async Task A_repeated_start_is_ambiguous_even_when_only_its_second_occurrence_is_bookable()
    {
        await using var app = StartApp(Instant.FromUtc(2026, 10, 31, 12, 0));
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        await PutProfileAsync(owner, Chicago, version: 1);
        await PutHoursAsync(owner, 1, new WeeklyPeriod(7, 90, 180)); // Sunday 01:30-03:00

        // The first 01:30 runs into the second 01:00, when the shop is closed.
        var service = await CreateServiceAsync(owner, minutes: 90);

        var availability = await GetAsync(owner, $"serviceId={service}&from=2026-11-01&to=2026-11-01");

        Assert.Equal(["2026-11-01T01:30:00-06:00/2026-11-01T03:00:00-06:00"], Text(availability));
        var slot = Assert.Single(availability.Slots);
        Assert.True(slot.StartIsAmbiguous);
        Assert.False(slot.EndIsAmbiguous);
    }

    /// <summary>In the expected slots, * marks a time reported as ambiguous.</summary>
    [Theory]
    // Every occurrence of a repeated time, at both ends; the repeated hour excludes 02:00.
    [InlineData(
        Chicago, "2026-10-31T12:00Z", "2026-11-01", 60, 120, 60,
        "01:00-05:00*/01:00-06:00* 01:15-05:00*/01:15-06:00* 01:30-05:00*/01:30-06:00* 01:45-05:00*/01:45-06:00* 01:00-06:00*/02:00-06:00")]
    // Only the end.
    [InlineData(Chicago, "2026-10-31T12:00Z", "2026-11-01", 45, 75, 30, "00:45-05:00/01:15-05:00*")]
    // Notice leaves only the second 01:30.
    [InlineData(Chicago, "2026-11-01T05:00Z", "2026-11-01", 90, 120, 30, "01:30-06:00*/02:00-06:00")]
    // A half-hour rollback.
    [InlineData(
        "Australia/Lord_Howe", "2026-04-04T00:00Z", "2026-04-05", 75, 135, 30,
        "01:15+11:00/01:45+11:00* 01:30+11:00*/01:30+10:30* 01:45+11:00*/01:45+10:30* 01:30+10:30*/02:00+10:30 01:45+10:30*/02:15+10:30")]
    // A spring change, where the offsets differ but no time repeats.
    [InlineData(
        Chicago, "2026-03-07T12:00Z", "2026-03-08", 90, 210, 30,
        "01:30-06:00/03:00-05:00 01:45-06:00/03:15-05:00 03:00-05:00/03:30-05:00")]
    // An ordinary Sunday.
    [InlineData(Chicago, "2026-06-06T12:00Z", "2026-06-07", 90, 150, 60, "01:30-05:00/02:30-05:00")]
    public async Task Each_end_of_a_slot_says_whether_its_own_local_time_is_ambiguous(
        string zone, string now, string sunday, int opens, int closes, int minutes, string expected)
    {
        await using var app = StartApp(Instant.FromDateTimeOffset(DateTimeOffset.Parse(now, CultureInfo.InvariantCulture)));
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        await PutProfileAsync(owner, zone, version: 1);
        await PutHoursAsync(owner, 1, new WeeklyPeriod(7, opens, closes));
        var service = await CreateServiceAsync(owner, minutes);

        var availability = await GetAsync(owner, $"serviceId={service}&from={sunday}&to={sunday}");

        Assert.Equal(
            expected.Split(' '),
            availability.Slots.Select(s =>
                $"{s.Start:HH:mmzzz}{(s.StartIsAmbiguous ? "*" : "")}/{s.End:HH:mmzzz}{(s.EndIsAmbiguous ? "*" : "")}"));
    }

    // --- Who may read, and whose data ---

    [Fact]
    public async Task Staff_see_the_same_availability_as_the_owner()
    {
        await using var app = StartApp(Monday7Am);
        var (shop, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        var service = await ConfigureAsync(owner);
        using var staff = app.CreateClient();
        await staff.SignInAsync(await shop.AddStaffAsync(fixture.Api.Services), TestShop.DefaultPassword, Ct);

        var query = $"serviceId={service}&from=2026-06-01&to=2026-06-07";
        var forOwner = await owner.Http.GetStringAsync($"/api/availability?{query}", Ct);
        var forStaff = await staff.Http.GetStringAsync($"/api/availability?{query}", Ct);

        Assert.NotEmpty((await GetAsync(owner, query)).Slots);
        Assert.Equal(forOwner, forStaff);
    }

    [Fact]
    public async Task Anonymous_requests_get_401()
    {
        await using var app = StartApp(Monday7Am);
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        var service = await ConfigureAsync(owner);
        using var anonymous = app.CreateClient();

        using var valid = await anonymous.Http.GetAsync($"/api/availability?serviceId={service}", Ct);
        using var invalid = await anonymous.Http.GetAsync("/api/availability?from=nonsense", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, valid.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
    }

    [Fact]
    public async Task Unknown_and_other_shop_services_give_identical_404s()
    {
        await using var app = StartApp(Monday7Am);
        var (_, ownerA) = await app.SignedInOwnerAsync();
        var (shopB, ownerB) = await app.SignedInOwnerAsync();
        using var disposeA = ownerA;
        using var disposeB = ownerB;
        await ConfigureAsync(ownerA);
        var serviceB = await ConfigureAsync(ownerB);

        using var unknown = await ownerA.Http.GetAsync($"/api/availability?serviceId={Guid.NewGuid()}", Ct);
        using var otherShop = await ownerA.Http.GetAsync(
            $"/api/availability?serviceId={serviceB}&tenantId={shopB.TenantId}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherShop.StatusCode);
        Assert.Equal(await ComparableAsync(unknown), await ComparableAsync(otherShop));
        Assert.NotEmpty((await GetAsync(ownerB, $"serviceId={serviceB}")).Slots); // it does exist, for B
    }

    [Fact]
    public async Task Each_shop_gets_slots_from_its_own_configuration_only()
    {
        await using var app = StartApp(Monday7Am);
        var (_, ownerA) = await app.SignedInOwnerAsync();
        var (_, ownerB) = await app.SignedInOwnerAsync();
        using var disposeA = ownerA;
        using var disposeB = ownerB;
        var serviceA = await ConfigureAsync(ownerA);
        await ConfigureAsync(ownerB);
        var before = await GetAsync(ownerA, $"serviceId={serviceA}");

        await CreateClosureAsync(ownerB, new(new(2026, 6, 1), new(2026, 7, 1), null, null));
        await PutHoursAsync(ownerB, 2);

        Assert.Equal(Text(before), Text(await GetAsync(ownerA, $"serviceId={serviceA}")));
    }

    [Fact]
    public async Task The_internal_closure_reason_never_appears()
    {
        await using var app = StartApp(Monday7Am);
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        var service = await ConfigureAsync(owner);
        await CreateClosureAsync(owner, new(new(2026, 6, 1), new(2026, 6, 1), 540, 570, "Confidential-Marker"));

        var json = await owner.Http.GetStringAsync($"/api/availability?serviceId={service}", Ct);

        Assert.DoesNotContain("Confidential-Marker", json, StringComparison.OrdinalIgnoreCase);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(
            ["serviceId", "timeZone", "from", "to", "bookableFrom", "bookableTo", "slots"],
            document.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.All(
            document.RootElement.GetProperty("slots").EnumerateArray(),
            s => Assert.Equal(["start", "end", "startIsAmbiguous", "endIsAmbiguous"], s.EnumerateObject().Select(p => p.Name)));
    }

    // --- Dates ---

    [Fact]
    public async Task Without_dates_it_covers_seven_dates_from_the_shops_today()
    {
        // 02:42 UTC on 3 December is still 2 December in Chicago.
        await using var app = StartApp(Instant.FromUtc(2026, 12, 3, 2, 42));
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        var service = await ConfigureAsync(owner);

        var availability = await GetAsync(owner, $"serviceId={service}");

        Assert.Equal((new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 8)), (availability.From, availability.To));
        Assert.Equal(
            (new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 31)), (availability.BookableFrom, availability.BookableTo));
        Assert.Equal(
            Enumerable.Range(3, 6).Select(d => new DateOnly(2026, 12, d)), // the 2nd has already closed
            Dates(availability));
    }

    [Theory]
    [InlineData("2026-06-01", "2026-06-01", 1)]
    [InlineData("2026-06-01", "2026-06-14", 14)] // the longest range
    [InlineData("2026-05-25", "2026-06-02", 2)]  // clipped at today
    [InlineData("2026-06-29", "2026-07-05", 2)]  // clipped at the 30th date, 30 June
    [InlineData("2026-06-30", "2026-06-30", 1)]  // last bookable date
    [InlineData("2026-07-01", "2026-07-01", 0)]  // first date past the horizon
    [InlineData("2026-05-31", "2026-05-31", 0)]  // yesterday
    [InlineData("0001-01-01", "0001-01-14", 0)]
    [InlineData("9999-12-18", "9999-12-31", 0)]
    public async Task Valid_ranges_are_inclusive_and_clipped_to_the_bookable_dates(string from, string to, int dates)
    {
        await using var app = StartApp(Monday7Am);
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        var service = await ConfigureAsync(owner);

        var availability = await GetAsync(owner, $"serviceId={service}&from={from}&to={to}");

        Assert.Equal(dates, Dates(availability).Count());
        Assert.Equal((from, to), ($"{availability.From:yyyy-MM-dd}", $"{availability.To:yyyy-MM-dd}"));
        Assert.Equal(
            (new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30)), (availability.BookableFrom, availability.BookableTo));
    }

    [Fact]
    public async Task A_closure_that_ends_today_counts_when_the_shops_date_is_behind_utc()
    {
        // 00:30 UTC on 2 June is 19:30 on 1 June in Chicago.
        await using var app = StartApp(Instant.FromUtc(2026, 6, 2, 0, 30));
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        await PutProfileAsync(owner, Chicago, version: 1);
        await PutHoursAsync(owner, 1, new WeeklyPeriod(1, 1320, 1380)); // Monday 22:00-23:00
        var service = await CreateServiceAsync(owner, minutes: 30);
        await CreateClosureAsync(owner, new(new(2026, 5, 31), new(2026, 6, 1), null, null));

        Assert.Empty((await GetAsync(owner, $"serviceId={service}&from=2026-06-01&to=2026-06-01")).Slots);
    }

    [Theory]
    [InlineData(-1, "09:00")]
    [InlineData(0, "09:00")]
    [InlineData(1, "09:15")]
    public async Task Two_hours_notice_is_inclusive(int seconds, string first)
    {
        await using var app = StartApp(Monday7Am + Duration.FromSeconds(seconds));
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        var service = await ConfigureAsync(owner);

        Assert.Equal(first, Starts(await GetAsync(owner, $"serviceId={service}&from=2026-06-01&to=2026-06-01"))[0]);
    }

    [Theory]
    [InlineData("from=2026-06-01", "to")]
    [InlineData("to=2026-06-01", "from")]
    [InlineData("from=2026-06-02&to=2026-06-01", "to")]
    [InlineData("from=2026-06-01&to=2026-06-15", "to")] // 15 dates
    [InlineData("from=2026-02-30&to=2026-03-01", "from")]
    [InlineData("from=06/01/2026&to=2026-06-02", "from")]
    [InlineData("from=2026-06-01T00:00:00Z&to=2026-06-02", "from")]
    [InlineData("from=2026-6-1&to=2026-06-02", "from")]
    [InlineData("from=-0001-01-01&to=2026-06-02", "from")]
    [InlineData("from=2026-06-01&to=", "to")]
    [InlineData("from=2026-06-01&from=2026-06-02&to=2026-06-03", "from")]
    public async Task Incomplete_reversed_too_long_and_invalid_ranges_give_400(string dates, string field)
    {
        await using var app = StartApp(Monday7Am);
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        var service = await ConfigureAsync(owner);

        using var response = await owner.Http.GetAsync($"/api/availability?serviceId={service}&{dates}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal([field], (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct))!.Errors.Keys);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?serviceId=")]
    [InlineData("?serviceId=not-a-guid")]
    public async Task A_missing_or_malformed_service_gives_400(string query)
    {
        await using var app = StartApp(Monday7Am);
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;

        using var response = await owner.Http.GetAsync($"/api/availability{query}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    // --- One clock reading, one snapshot ---

    [Fact]
    public async Task The_clock_is_read_exactly_once_per_request()
    {
        await using var app = StartApp(Monday7Am);
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        var service = await ConfigureAsync(owner);
        var before = app.Clock.Reads;

        await GetAsync(owner, $"serviceId={service}");

        Assert.Equal(1, app.Clock.Reads - before);
    }

    [Fact]
    public async Task A_save_that_commits_while_the_configuration_is_being_read_is_seen_entirely_or_not_at_all()
    {
        var meanwhile = new RunAfterProfileRead();
        await using var app = StartApp(Monday7Am, meanwhile);
        var (shop, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        var service = await ConfigureAsync(owner); // every day 09:00-10:00, 30 minutes
        var query = $"serviceId={service}&from=2026-06-01&to=2026-06-01";
        meanwhile.Arm(async () =>
        {
            await using var other = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
            await other.ExecuteAsync("UPDATE opening_periods SET opens_minute = 840, closes_minute = 960", Ct);
            await other.ExecuteAsync("UPDATE services SET duration_minutes = 120", Ct);
            await other.ExecuteAsync("COMMIT", Ct);
        });

        var during = await GetAsync(owner, query);

        Assert.True(meanwhile.Ran);
        Assert.Equal(["09:00", "09:15", "09:30"], Starts(during));          // old hours with the old duration
        Assert.Equal(["14:00"], Starts(await GetAsync(owner, query))); // new hours with the new duration
    }

    [Fact]
    public async Task Capacity_does_not_change_availability_because_nothing_is_occupied_yet()
    {
        await using var app = StartApp(Monday7Am);
        var (_, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        var service = await ConfigureAsync(owner);
        var before = Text(await GetAsync(owner, $"serviceId={service}"));

        await PutProfileAsync(owner, Chicago, version: 2, capacity: 100);

        Assert.NotEmpty(before);
        Assert.Equal(before, Text(await GetAsync(owner, $"serviceId={service}")));
    }

    // --- Faulty stored configuration ---

    [Theory]
    [InlineData("UPDATE shop_profiles SET time_zone = 'Not/AZone'")]
    [InlineData("UPDATE shop_profiles SET time_zone = 'UTC+05'")] // NodaTime could resolve it, but it is not a zone
    [InlineData("DELETE FROM opening_periods; DELETE FROM shop_schedules")]
    [InlineData("DELETE FROM shop_profiles")]
    [InlineData("INSERT INTO opening_periods SELECT tenant_id, weekday, 599, 700 FROM opening_periods WHERE weekday = 1")]
    public async Task Faulty_stored_configuration_is_a_logged_500_and_never_looks_closed(string fault)
    {
        await using var app = StartApp(Monday7Am);
        var (shop, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        var service = await ConfigureAsync(owner);
        await using (var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct))
        {
            await connection.ExecuteAsync($"{fault}; COMMIT", Ct);
        }

        using var response = await owner.Http.GetAsync($"/api/availability?serviceId={service}", Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(ShopConfiguration, (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!.Type);
        Assert.Single(app.Errors, e => e.Contains($"{shop.TenantId}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_owner_can_correct_an_invalid_stored_zone_and_availability_returns()
    {
        await using var app = StartApp(Monday7Am);
        var (shop, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        var service = await ConfigureAsync(owner);
        await using (var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct))
        {
            await connection.ExecuteAsync("UPDATE shop_profiles SET time_zone = 'Not/AZone'; COMMIT", Ct);
        }

        using var broken = await owner.Http.GetAsync($"/api/availability?serviceId={service}", Ct);
        await PutProfileAsync(owner, Chicago, version: 2);

        Assert.Equal(HttpStatusCode.InternalServerError, broken.StatusCode);
        Assert.NotEmpty((await GetAsync(owner, $"serviceId={service}")).Slots);
    }

    [Fact]
    public async Task An_unknown_service_is_reported_before_faulty_configuration()
    {
        await using var app = StartApp(Monday7Am);
        var (shop, owner) = await app.SignedInOwnerAsync();
        using var dispose = owner;
        await using (var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct))
        {
            await connection.ExecuteAsync("UPDATE shop_profiles SET time_zone = 'Not/AZone'; COMMIT", Ct);
        }

        using var response = await owner.Http.GetAsync($"/api/availability?serviceId={Guid.NewGuid()}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // --- Configuring through the API ---

    /// <summary>Chicago, open every day 09:00-10:00, with one 30-minute service.</summary>
    private static async Task<Guid> ConfigureAsync(ApiClient owner)
    {
        await PutProfileAsync(owner, Chicago, version: 1);
        await PutHoursAsync(owner, 1, [.. Enumerable.Range(1, 7).Select(d => new WeeklyPeriod(d, 540, 600))]);
        return await CreateServiceAsync(owner, minutes: 30);
    }

    private static async Task PutProfileAsync(ApiClient owner, string zone, int version, int capacity = 1)
    {
        using var response = await owner.Http.PutAsJsonAsync(
            "/api/shop", new UpdateShopRequest("Shop", zone, "EUR", "en", capacity, version), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task PutHoursAsync(ApiClient owner, int version, params WeeklyPeriod[] periods)
    {
        using var response = await owner.Http.PutAsJsonAsync(
            "/api/shop/hours", new UpdateWeeklyHoursRequest(version, periods), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<Guid> CreateServiceAsync(ApiClient owner, int minutes)
    {
        using var response = await owner.Http.PostAsJsonAsync(
            "/api/shop/services", new CreateServiceRequest("Repair", minutes, null, null), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ServiceResponse>(Ct))!.Id;
    }

    private static async Task<ClosureResponse> CreateClosureAsync(ApiClient owner, CreateClosureRequest closure)
    {
        using var response = await owner.Http.PostAsJsonAsync("/api/shop/closures", closure, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ClosureResponse>(Ct))!;
    }

    private static async Task<AvailabilityResponse> GetAsync(ApiClient client, string query) =>
        (await client.Http.GetFromJsonAsync<AvailabilityResponse>($"/api/availability?{query}", Ct))!;

    private static string[] Text(AvailabilityResponse availability) =>
        [.. availability.Slots.Select(s => $"{s.Start:yyyy-MM-ddTHH:mm:sszzz}/{s.End:yyyy-MM-ddTHH:mm:sszzz}")];

    private static string[] Starts(AvailabilityResponse availability) =>
        [.. availability.Slots.Select(s => $"{s.Start:HH:mm}")];

    private static IEnumerable<DateOnly> Dates(AvailabilityResponse availability) =>
        availability.Slots.Select(s => DateOnly.FromDateTime(s.Start.DateTime)).Distinct();

    private static async Task<(int?, string?, string?, string?)> ComparableAsync(HttpResponseMessage response)
    {
        var problem = (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!;
        return (problem.Status, problem.Type, problem.Title, problem.Detail);
    }

    // --- The real app with a fixed clock ---

    private App StartApp(Instant now, IInterceptor? interceptor = null) => new(fixture, now, interceptor);

    private sealed class App : IAsyncDisposable
    {
        private readonly IntegrationFixture _fixture;
        private readonly WebApplicationFactory<Program> _host;
        private readonly CapturedLogs _logs = new();

        public App(IntegrationFixture fixture, Instant now, IInterceptor? interceptor)
        {
            _fixture = fixture;
            Clock = new FixedClock(now);
            _host = fixture.Api.WithWebHostBuilder(b => b
                .ConfigureLogging(l => l.AddProvider(_logs))
                .ConfigureTestServices(services =>
                {
                    services.AddSingleton<IClock>(Clock);
                    if (interceptor is not null)
                    {
                        services.ConfigureDbContext<AppDbContext>(options => options.AddInterceptors(interceptor));
                    }
                }));
        }

        public FixedClock Clock { get; }

        public IReadOnlyCollection<string> Errors => _logs.Errors;

        public ApiClient CreateClient() => new(_host.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false }));

        public async Task<(TestShop Shop, ApiClient Client)> SignedInOwnerAsync()
        {
            var shop = await TestShop.CreateAsync(_fixture.Api.Services, Ct);
            var client = CreateClient();
            await client.SignInAsync(shop, Ct);
            return (shop, client);
        }

        public async ValueTask DisposeAsync()
        {
            await _host.DisposeAsync();
            _logs.Dispose();
        }
    }

    private sealed class FixedClock(Instant now) : IClock
    {
        private int _reads;

        public int Reads => _reads;

        public Instant GetCurrentInstant()
        {
            Interlocked.Increment(ref _reads);
            return now;
        }
    }

    /// <summary>Runs something once, right after the availability request has read the shop profile.</summary>
    private sealed class RunAfterProfileRead : DbCommandInterceptor
    {
        private Func<Task>? _action;

        public bool Ran { get; private set; }

        public void Arm(Func<Task> action) => _action = action;

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM shop_profiles", StringComparison.Ordinal)
                && Interlocked.Exchange(ref _action, null) is { } action)
            {
                await action();
                Ran = true;
            }

            return result;
        }
    }

    private sealed class CapturedLogs : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _errors = new();

        public IReadOnlyCollection<string> Errors => _errors;

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                _errors.Enqueue(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }
}

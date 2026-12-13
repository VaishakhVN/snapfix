using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Api;

/// <summary>
/// The counter devices an owner or staff member chooses from to start a counter session (ADR 0026, ADR 0013): owners and staff read
/// this shop's devices, a counter device is refused, and each device is only its account ID and login email.
/// </summary>
public sealed class CounterDeviceListTests(IntegrationFixture fixture)
{
    private static readonly string[] DeviceFields = ["email", "id"];

    [Fact]
    public async Task Owners_and_staff_read_this_shops_counter_devices()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        var device = await shop.Account.AddCounterDeviceAsync(fixture.Api.Services);
        var deviceId = await IdOfAsync(fixture, device);
        var staffEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var staff = await shop.SignInAsync(staffEmail);

        foreach (var client in new[] { owner, staff })
        {
            var list = await ListAsync(client);
            Assert.Contains(list.Items, d => d.Id == deviceId && d.Email == device);
            Assert.DoesNotContain(list.Items, d => d.Email == staffEmail);
        }
    }

    [Fact]
    public async Task Another_shops_counter_devices_are_not_listed()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        var own = await shop.Account.AddCounterDeviceAsync(fixture.Api.Services);

        await using var other = await BookingTests.StartAsync(fixture);
        var foreign = await other.Account.AddCounterDeviceAsync(fixture.Api.Services);
        var foreignId = await IdOfAsync(fixture, foreign);

        var list = await ListAsync(owner);
        Assert.Contains(list.Items, d => d.Email == own);
        Assert.DoesNotContain(list.Items, d => d.Id == foreignId || d.Email == foreign);
    }

    [Fact]
    public async Task A_counter_device_is_refused()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var device = await shop.SignInAsync(await shop.Account.AddCounterDeviceAsync(fixture.Api.Services));

        var response = await device.Http.GetAsync("/api/shop/counter-devices", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Each_device_carries_only_its_account_ID_and_login_email()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        var device = await shop.Account.AddCounterDeviceAsync(fixture.Api.Services);

        using var json = JsonDocument.Parse(await owner.Http.GetStringAsync("/api/shop/counter-devices", Ct));
        var entry = json.RootElement.GetProperty("items").EnumerateArray()
            .Single(e => e.GetProperty("email").GetString() == device);
        Assert.Equal(DeviceFields, entry.EnumerateObject().Select(p => p.Name).Order());
    }

    private static async Task<CounterDeviceList> ListAsync(ApiClient client) =>
        (await client.Http.GetFromJsonAsync<CounterDeviceList>("/api/shop/counter-devices", Ct))!;
}

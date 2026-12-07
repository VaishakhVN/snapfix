namespace SnapFix.IntegrationTests.Assistant;

public sealed partial class TurnTests
{
    /// <summary>An inactive shop calls no model and replies nothing (ADR 0021), even for a message stored before.</summary>
    [Fact]
    public async Task A_turn_of_a_shop_deactivated_since_calls_no_model_and_replies_nothing()
    {
        await using var turns = await StartAsync();
        turns.Model.Reply(Say("ask-device"));
        await turns.ReceiveAsync("My screen is cracked");
        await turns.Shop.SqlAsync($"UPDATE tenants SET is_active = false WHERE id = '{turns.Shop.TenantId}'");

        await turns.RunAllAsync();

        Assert.Equal(0, turns.Model.Calls);
        Assert.Empty(await turns.RepliesAsync());
    }
}

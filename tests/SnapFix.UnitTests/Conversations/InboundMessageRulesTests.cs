using System.Globalization;
using SnapFix.Api.Modules.Conversations;
using SnapFix.Api.Modules.Conversations.Domain;

namespace SnapFix.UnitTests.Conversations;

public sealed class InboundMessageRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("STOP", ConsentChange.OptedOut)]
    [InlineData("StopAll", ConsentChange.OptedOut)]
    [InlineData(" \t unsubscribe \r\n", ConsentChange.OptedOut)]
    [InlineData("start", ConsentChange.OptedIn)]
    [InlineData("Please stop", null)]
    [InlineData("STOP.", null)]
    [InlineData("STOP ALL", null)]
    [InlineData("CANCEL", null)]
    [InlineData("", null)]
    public void Only_a_whole_keyword_changes_consent(string text, ConsentChange? expected) =>
        Assert.Equal(expected, OptOutKeywords.Parse(text));

    [Fact]
    public void Keywords_do_not_depend_on_the_culture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR"); // where the upper case of i is not I
            Assert.Equal(ConsentChange.OptedOut, OptOutKeywords.Parse("unsubscribe"));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData("+12", true)]
    [InlineData("+123456789012345", true)]
    [InlineData("+1", false)]
    [InlineData("+1234567890123456", false)]
    [InlineData("+0123456", false)]
    [InlineData("123456", false)]
    [InlineData("+1 555 0100", false)]
    [InlineData("+15550100\n", false)]
    [InlineData("+1٥٥٥", false)] // digits, but not ASCII
    [InlineData("", false)]
    public void Addresses_must_already_be_E164(string from, bool valid) =>
        Assert.Equal(valid, !Validate(from: from).ContainsKey("from"));

    [Fact]
    public void Text_needs_content_that_can_be_stored()
    {
        Assert.Empty(Validate(text: new string('x', 4000)));
        Assert.Empty(Validate(text: "📱 ok"));
        string[] invalid = ["", "  \n", new string('x', 4001), "a\0b", "a\ud83d", "\udcf1a"];
        foreach (var text in invalid)
        {
            Assert.Contains("text", Validate(text: text));
        }
    }

    [Fact]
    public void Photos_may_replace_text_but_are_limited()
    {
        Assert.Empty(Validate(text: " ", photos: 1));
        Assert.Empty(Validate(photos: 3));
        Assert.Contains("photos", Validate(photos: 4));
        Assert.Contains("text", Validate(text: "a\0b", photos: 1));
    }

    [Fact]
    public void Provider_IDs_are_limited()
    {
        Assert.Empty(Validate(id: new string('x', 200)));
        string[] invalid = ["", " ", new string('x', 201), "a\0"];
        foreach (var id in invalid)
        {
            Assert.Contains("providerMessageId", Validate(id: id));
        }
    }

    [Fact]
    public void Other_channels_and_a_missing_time_are_refused()
    {
        Assert.Contains("channel", InboundMessageRules.Validate((ChannelType)1, "id", "+15550100", "Hi", 0, Now));
        Assert.Contains("receivedAt", InboundMessageRules.Validate(ChannelType.Simulated, "id", "+15550100", "Hi", 0, default));
    }

    [Fact]
    public void Logging_a_message_leaves_out_what_the_customer_sent()
    {
        var logged = new InboundMessage(ChannelType.Simulated, "secret-id", "+15550100", "to", "secret text", Now, Photos: []).ToString();

        Assert.DoesNotContain("secret", logged, StringComparison.Ordinal);
        Assert.DoesNotContain("+1555", logged, StringComparison.Ordinal);
    }

    private static Dictionary<string, string[]> Validate(string id = "id", string from = "+15550100", string text = "Hi", int photos = 0) =>
        InboundMessageRules.Validate(ChannelType.Simulated, id, from, text, photos, Now);
}

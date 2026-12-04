using SnapFix.Api.Modules.Assistant.Domain;

namespace SnapFix.UnitTests.Assistant;

public sealed class HazardDetectorTests
{
    [Theory]
    // Explicit danger signs.
    [InlineData("There is smoke coming out", HandoffReason.UrgentHazard)]
    [InlineData("it's SMOKING!!!", HandoffReason.UrgentHazard)]
    [InlineData("my phone caught fire", HandoffReason.UrgentHazard)]
    [InlineData("the back is swollen", HandoffReason.UrgentHazard)]
    [InlineData("battery looks swolen", HandoffReason.UrgentHazard)]
    [InlineData("The case is bulging", HandoffReason.UrgentHazard)]
    [InlineData("I hear a hissing noise", HandoffReason.UrgentHazard)]
    [InlineData("It gets extremely hot", HandoffReason.UrgentHazard)]
    [InlineData("too hot to touch", HandoffReason.UrgentHazard)]
    [InlineData("extreme heat near the camera", HandoffReason.UrgentHazard)]
    [InlineData("a burning smell", HandoffReason.UrgentHazard)]
    [InlineData("it smells like something burnt", HandoffReason.UrgentHazard)]
    [InlineData("It burned my hand", HandoffReason.UrgentHazard)]
    [InlineData("ｓｍｏｋｅ", HandoffReason.UrgentHazard)] // full-width letters
    [InlineData("smo\u200Bke", HandoffReason.UrgentHazard)] // a zero-width space
    [InlineData("no smoke so far", HandoffReason.UrgentHazard)] // negation is not understood, on purpose
    // Routine battery complaints, conservatively.
    [InlineData("My battery drains fast", HandoffReason.BatteryHazard)]
    [InlineData("replace the batteries", HandoffReason.BatteryHazard)]
    [InlineData("bad batery", HandoffReason.BatteryHazard)]
    [InlineData("it overheats when gaming", HandoffReason.BatteryHazard)]
    [InlineData("the power-bank died", HandoffReason.BatteryHazard)]
    // Liquid.
    [InlineData("I dropped it in water", HandoffReason.LiquidHazard)]
    [InlineData("Spilled coffee on the keyboard", HandoffReason.LiquidHazard)]
    [InlineData("it got wet", HandoffReason.LiquidHazard)]
    // Mixed: danger signs first, whatever else is mentioned and in whatever order.
    [InlineData("I spilled water on it and now it is smoking", HandoffReason.UrgentHazard)]
    [InlineData("battery drains fast, the screen is cracked, and there's a burning smell after it got wet", HandoffReason.UrgentHazard)]
    [InlineData("The battery is swelling", HandoffReason.UrgentHazard)]
    [InlineData("the battery died after it got wet", HandoffReason.BatteryHazard)]
    public void A_hazard_is_handed_off_before_the_model(string text, HandoffReason expected) =>
        Assert.Equal(expected, Handoffs.BeforeModel(text)?.Reason);

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("My screen is cracked")]
    [InlineData("Is it waterproof?")]
    [InlineData("The hotspot does not work")]
    [InlineData("the hot spot does not work")]
    [InlineData("It fires up but shows nothing")]
    [InlineData("Firefox crashes")]
    [InlineData("There is OLED burn-in")]
    [InlineData("can you do it tomorrow at 10?")]
    public void A_near_miss_is_not(string? text) => Assert.Null(Handoffs.BeforeModel(text));

    [Fact]
    public void The_texts_are_exactly_the_approved_ones()
    {
        Assert.Equal(
            "Leave the area now and call your local emergency number from a safe place. This automated assistant is also passing your message to the shop’s staff.",
            Handoffs.For(Hazard.Urgent).Text);
        Assert.Equal(
            "Please stop using or charging the device. If it is swelling, hissing, extremely hot, smoking, or giving off a burning smell, leave the area and call your local emergency number from a safe place. This automated assistant is passing your message to the shop’s staff.",
            Handoffs.For(Hazard.Battery).Text);
        Assert.Equal(
            "Please stop using or charging the device. Avoid touching wet electrical equipment or cables. This automated assistant is passing your message to the shop’s staff.",
            Handoffs.For(Hazard.Liquid).Text);
    }
}

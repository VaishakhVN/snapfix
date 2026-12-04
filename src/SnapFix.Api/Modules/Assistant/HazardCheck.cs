using System.Text.RegularExpressions;
using SnapFix.Api.Modules.Assistant.Domain;

namespace SnapFix.Api.Modules.Assistant;

/// <summary>
/// The deterministic hazard check, before any model. A seam so that tests can make it run out of time, which the detector's
/// own patterns cannot be made to do on purpose.
/// </summary>
internal interface IHazardCheck
{
    /// <summary>The handoff that the text needs, or null.</summary>
    /// <exception cref="RegexMatchTimeoutException">The check ran out of time.</exception>
    Handoff? BeforeModel(string? customerText);
}

internal sealed class HazardCheck : IHazardCheck
{
    public Handoff? BeforeModel(string? customerText) => Handoffs.BeforeModel(customerText);
}

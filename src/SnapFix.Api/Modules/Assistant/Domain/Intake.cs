using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Assistant.Domain;

public enum IntakeField
{
    /// <summary>As the customer reported it.</summary>
    Device,

    /// <summary>As the customer reported it. Never a diagnosis.</summary>
    Symptoms,

    /// <summary>What an assistant saw in a photo: "AI observation, unverified", until staff correct it.</summary>
    PhotoObservation,
}

public enum IntakeAuthor
{
    Assistant,
    Staff,

    /// <summary>Typed by the customer at the shop's counter (ADR 0013). As unverified as the assistant's.</summary>
    Customer,
}

/// <summary>One recorded value of one field. Rows are only ever added, so every earlier value stays visible.</summary>
public sealed class IntakeRevision : ITenantOwned
{
    public const int ValueMaxLength = 1000;

    private IntakeRevision()
    {
    }

    private IntakeRevision(
        Guid tenantId, Guid conversationId, IntakeField field, string? value, Guid? staffUserId, DateTimeOffset at,
        IntakeAuthor? author = null)
    {
        Id = Guid.CreateVersion7();
        TenantId = tenantId;
        ConversationId = conversationId;
        Field = field;
        Value = value;
        Author = author ?? (staffUserId is null ? IntakeAuthor.Assistant : IntakeAuthor.Staff);
        StaffUserId = staffUserId;
        RecordedAt = at;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ConversationId { get; private set; }

    /// <summary>Order within the conversation.</summary>
    public long Sequence { get; private set; }

    public IntakeField Field { get; private set; }

    /// <summary>Null if staff cleared the field.</summary>
    public string? Value { get; private set; }

    public IntakeAuthor Author { get; private set; }

    public Guid? StaffUserId { get; private set; }

    public DateTimeOffset RecordedAt { get; private set; }

    public static IntakeRevision ByAssistant(
        Guid tenantId, Guid conversationId, IntakeField field, string value, DateTimeOffset at) =>
        new(tenantId, conversationId, field, Valid(value), null, at);

    /// <summary>What the customer typed at the counter: the device or the symptoms, never a photo observation.</summary>
    public static IntakeRevision ByCustomer(
        Guid tenantId, Guid conversationId, IntakeField field, string value, DateTimeOffset at) =>
        field == IntakeField.PhotoObservation
            ? throw new ArgumentException("A customer reports a device or symptoms.", nameof(field))
            : new(tenantId, conversationId, field, Valid(value), null, at, IntakeAuthor.Customer);

    /// <param name="tenantId">The shop.</param>
    /// <param name="conversationId">The customer's conversation.</param>
    /// <param name="field">What is corrected.</param>
    /// <param name="value">Null to clear it.</param>
    /// <param name="staffUserId">Who corrects it.</param>
    /// <param name="at">When.</param>
    public static IntakeRevision ByStaff(
        Guid tenantId, Guid conversationId, IntakeField field, string? value, Guid staffUserId, DateTimeOffset at) =>
        staffUserId == Guid.Empty
            ? throw new ArgumentException("A correction needs a person.", nameof(staffUserId))
            : new IntakeRevision(tenantId, conversationId, field, value is null ? null : Valid(value), staffUserId, at);

    public static bool IsValid(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= ValueMaxLength && !value.Contains('\0')
        && !value.EnumerateRunes().Any(r => r == System.Text.Rune.ReplacementChar);

    /// <summary>The value is left out of the error, which may be logged.</summary>
    private static string Valid(string value) =>
        IsValid(value) ? value : throw new ArgumentException($"A value has 1 to {ValueMaxLength} valid characters.", nameof(value));
}

/// <param name="Value">What counts now. Null if staff cleared it.</param>
/// <param name="Author">Who it is from.</param>
/// <param name="AssistantValue">What the assistant recorded first. Null if it recorded nothing.</param>
/// <param name="IsUnverifiedObservation">Show it as "AI observation, unverified".</param>
public sealed record EffectiveIntakeValue(
    string? Value, IntakeAuthor Author, string? AssistantValue, bool IsUnverifiedObservation);

/// <summary>
/// What counts in an intake: for each field the latest staff correction, and only without one the latest value from the
/// assistant or the customer.
/// So nothing an assistant records later, however often, replaces a correction.
/// </summary>
public static class EffectiveIntake
{
    public static IReadOnlyDictionary<IntakeField, EffectiveIntakeValue> From(IEnumerable<IntakeRevision> revisions) =>
        revisions.OrderBy(r => r.Sequence).GroupBy(r => r.Field).ToDictionary(g => g.Key, g =>
        {
            var active = g.LastOrDefault(r => r.Author == IntakeAuthor.Staff) ?? g.Last();
            return new EffectiveIntakeValue(
                active.Value,
                active.Author,
                g.FirstOrDefault(r => r.Author == IntakeAuthor.Assistant)?.Value,
                active is { Author: IntakeAuthor.Assistant, Field: IntakeField.PhotoObservation });
        });
}

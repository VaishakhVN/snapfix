using System.Security.Cryptography;
using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.Api.Modules.Conversations.Domain;

/// <summary>Why a counter session ended. Expiry is not stored: it follows from the times.</summary>
public enum CounterCloseReason
{
    /// <summary>The device closed it.</summary>
    Closed,

    /// <summary>The device started another.</summary>
    Replaced,
}

/// <summary>
/// One customer's turn at a shop's counter device (ADR 0013). Only the device that started it, and only while it is open and
/// has not expired, can read or change it. Closing it never touches the shop's request or booking.
/// </summary>
public sealed class CounterSession : ITenantOwned
{
    private CounterSession()
    {
    }

    public CounterSession(Guid tenantId, Guid deviceUserId, string reference, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7();
        TenantId = tenantId;
        DeviceUserId = deviceUserId;
        Reference = reference;
        OpenedAt = now;
        LastActivityAt = now;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>The counter device's account.</summary>
    public Guid DeviceUserId { get; private set; }

    /// <summary>What the customer and staff see, such as K-7Q2M9XKD. It is the contact's address, and authorizes nothing.</summary>
    public string Reference { get; private set; } = string.Empty;

    public DateTimeOffset OpenedAt { get; private set; }

    /// <summary>The last change by the device. Reading the session does not extend it.</summary>
    public DateTimeOffset LastActivityAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public CounterCloseReason? CloseReason { get; private set; }

    /// <summary>Created with the intake, so that a session nobody used leaves nothing in the inbox.</summary>
    public Guid? ConversationId { get; private set; }

    public DateTimeOffset? IntakeCompletedAt { get; private set; }

    /// <summary>Set when the safety check called staff. Nothing can be requested then.</summary>
    public string? HandoffReason { get; private set; }

    /// <summary>The device's ID for its request, so that a retry returns the same proposal.</summary>
    public Guid? SubmissionId { get; private set; }

    public Guid? ProposalId { get; private set; }

    public DateTimeOffset? SubmittedAt { get; private set; }

    public bool IsOpen(DateTimeOffset now, CounterLimits limits) =>
        ClosedAt is null && now < LastActivityAt + limits.IdleTimeout && now < OpenedAt + limits.AbsoluteTimeout;

    public void CompleteIntake(Guid conversationId, string? handoffReason, DateTimeOffset now)
    {
        if (IntakeCompletedAt is not null)
        {
            throw new InvalidOperationException("The intake was already completed.");
        }

        ConversationId = conversationId;
        HandoffReason = handoffReason;
        IntakeCompletedAt = now;
        Touch(now);
    }

    public void Submit(Guid submissionId, Guid proposalId, DateTimeOffset now)
    {
        if (IntakeCompletedAt is null || HandoffReason is not null || SubmissionId is not null)
        {
            throw new InvalidOperationException("Nothing can be requested in this session.");
        }

        SubmissionId = submissionId;
        ProposalId = proposalId;
        SubmittedAt = now;
        Touch(now);
    }

    public void Touch(DateTimeOffset now) => LastActivityAt = now > LastActivityAt ? now : LastActivityAt;

    public void Close(DateTimeOffset now)
    {
        ClosedAt ??= now;
        CloseReason ??= CounterCloseReason.Closed;
    }
}

/// <summary>How long a counter session lasts without activity, and at most.</summary>
public sealed record CounterLimits(TimeSpan IdleTimeout, TimeSpan AbsoluteTimeout);

/// <summary>A session's display reference: K- and eight characters, without look-alikes such as O, 0, I and 1.</summary>
public static class CounterReference
{
    public const int Length = 10;

    /// <summary>For PostgreSQL; the generator uses a subset of it.</summary>
    public const string Pattern = "^K-[0-9A-Z]{8}$";

    private const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    public static string New() => "K-" + RandomNumberGenerator.GetString(Alphabet, 8);
}

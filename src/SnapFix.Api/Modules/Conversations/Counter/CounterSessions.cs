using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Assistant.Contracts;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Modules.Scheduling.Contracts;
using SnapFix.Api.Modules.Shops.Contracts;

namespace SnapFix.Api.Modules.Conversations.Counter;

public enum CounterStage
{
    Intake,
    ChooseTime,
    HandedToStaff,
    Submitted,
}

/// <summary>
/// Counter sessions (ADR 0013). Every call runs in the request's tenant transaction, names the session and is made by the
/// device that started it; a session that is closed, expired or another device's is not found. Locks: the device's start
/// lock, then the session, then the contact and the conversation, then any booking lock.
/// </summary>
internal sealed partial class CounterSessions(
    AppDbContext db,
    ITenantContext tenant,
    IOptions<CounterOptions> options,
    ICustomerIntake intake,
    ITurnConversations conversations,
    IConversationLock conversationLock,
    ISlotDrafts drafts,
    ISlotFacts facts,
    IShopConfigurationReader shops,
    IApprovalSessionCloser approvals,
    TimeProvider time)
{
    public const int NameMaxLength = 100;
    public const int OffersPerSearch = 6;

    private CounterLimits Limits => new(options.Value.IdleTimeout, options.Value.AbsoluteTimeout);

    /// <summary>Closes the device's open session, if any, and starts another. Two starts by one device take turns.</summary>
    public async Task<CounterSession> StartAsync(Guid deviceUserId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var now = time.GetUtcNow();
        var key = CounterDeviceLock.KeyFor(deviceUserId);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
        await db.Set<CounterSession>()
            .Where(s => s.DeviceUserId == deviceUserId && s.ClosedAt == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.ClosedAt, now).SetProperty(x => x.CloseReason, CounterCloseReason.Replaced),
                cancellationToken);
        // The device's open approval session, if it has one, is replaced too (ADR 0026, section 10). The start lock is already held.
        await approvals.CloseDeviceSessionsAsync(deviceUserId, cancellationToken);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var session = new CounterSession(tenantId, deviceUserId, CounterReference.New(), now);
            // A reference that is taken is drawn again; nothing else conflicts while the start lock is held.
            var inserted = await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO counter_sessions (id, tenant_id, device_user_id, reference, opened_at, last_activity_at)
                VALUES ({session.Id}, {tenantId}, {deviceUserId}, {session.Reference}, {now}, {now})
                ON CONFLICT DO NOTHING
                """,
                cancellationToken);
            if (inserted == 1)
            {
                return await db.Set<CounterSession>().AsNoTracking().SingleAsync(s => s.Id == session.Id, cancellationToken);
            }
        }

        throw new InvalidOperationException("No free counter reference was found.");
    }

    /// <summary>The device's own open session, locked until the transaction ends, or null.</summary>
    public async Task<CounterSession?> LockOpenAsync(Guid sessionId, Guid deviceUserId, CancellationToken cancellationToken)
    {
        var session = await LockOwnAsync(sessionId, deviceUserId, cancellationToken);
        return session is not null && session.IsOpen(time.GetUtcNow(), Limits) ? session : null;
    }

    /// <summary>The device's own open session, unlocked, for a read. Reading it does not extend it.</summary>
    public async Task<CounterSession?> ReadOpenAsync(Guid sessionId, Guid deviceUserId, CancellationToken cancellationToken)
    {
        var session = await db.Set<CounterSession>().AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == sessionId && s.DeviceUserId == deviceUserId, cancellationToken);
        return session is not null && session.IsOpen(time.GetUtcNow(), Limits) ? session : null;
    }

    /// <summary>False if the device has no such session. Closing a closed or expired one again changes nothing else.</summary>
    public async Task<bool> CloseAsync(Guid sessionId, Guid deviceUserId, CancellationToken cancellationToken)
    {
        if (await LockOwnAsync(sessionId, deviceUserId, cancellationToken) is not { } session)
        {
            return false;
        }

        session.Close(time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Stores what the customer typed as their first message and as intake, then the safety check. A hazard, or a check that
    /// could not finish, calls staff: nothing can be requested then, and no model is involved either way.
    /// </summary>
    public async Task RecordIntakeAsync(CounterSession session, CounterIntakeRequest request, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var conversationId = await AddConversationAsync(session, now, cancellationToken);
        var answers = new SafetyAnswers(request.UrgentSigns, request.BatteryProblem, request.LiquidContact);
        var text =
            $"""
            Counter intake {session.Reference}
            Device: {request.Device}
            Problem: {request.Problem}
            Urgent signs now: {YesNo(answers.UrgentSigns)}
            Battery problem: {YesNo(answers.BatteryProblem)}
            Liquid contact: {YesNo(answers.LiquidContact)}
            """.ReplaceLineEndings("\n");
        await AddMessageAsync(conversationId, $"counter-{session.Id:N}-intake", text, now, cancellationToken);

        if (!await intake.RecordAsync(conversationId, request.Device, request.Problem, cancellationToken))
        {
            throw new InvalidOperationException("The counter's conversation was not found.");
        }

        var handoff = intake.Screen(answers, request.Device, request.Problem);
        if (handoff is not null)
        {
            // The caller's lock order holds: the session, then the contact and the conversation (taken by the intake).
            await conversations.HandToStaffAsync(conversationId, cancellationToken);
            await conversations.ReportHazardAsync(conversationId, cancellationToken);
        }

        session.CompleteIntake(conversationId, handoff?.Reason, now);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Offers up to six times for the service, from the date on. Only offers can be requested.</summary>
    public async Task<IReadOnlyList<OfferFacts>> OfferTimesAsync(
        CounterSession session, Guid serviceId, DateOnly? from, CancellationToken cancellationToken)
    {
        var conversationId = session.ConversationId!.Value;
        var found = await drafts.FindAsync(serviceId, from, OffersPerSearch, cancellationToken);
        if (!await conversationLock.TryLockAsync(conversationId, cancellationToken))
        {
            throw new InvalidOperationException("The counter's conversation was not found.");
        }

        await drafts.OfferAsync(conversationId, found, cancellationToken);
        var current = await facts.ReadCurrentOffersAsync(conversationId, [.. found.Select(o => o.OfferId)], cancellationToken);
        session.Touch(time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return [.. current.Values.OrderBy(o => o.Time.StartsAt)];
    }

    /// <summary>
    /// Asks staff for one of this session's offers, with the customer's details as a message to staff. False if the time
    /// cannot be requested any more; the caller must then roll back and let the customer choose again.
    /// </summary>
    public async Task<bool> RequestAsync(
        CounterSession session, CounterRequestRequest request, CancellationToken cancellationToken)
    {
        var conversationId = session.ConversationId!.Value;
        var offers = await facts.ReadCurrentOffersAsync(conversationId, [request.OfferId], cancellationToken);
        if (!offers.TryGetValue(request.OfferId, out var offer))
        {
            return false;
        }

        if (!await conversationLock.TryLockAsync(conversationId, cancellationToken))
        {
            throw new InvalidOperationException("The counter's conversation was not found.");
        }

        var now = time.GetUtcNow();
        var text =
            $"""
            Counter request {session.Reference}
            Name: {request.Name.Trim()}
            Phone: {request.Phone.Trim()}
            """.ReplaceLineEndings("\n");
        await AddMessageAsync(conversationId, $"counter-{session.Id:N}-request", text, now, cancellationToken);

        var result = await drafts.RequestAsync(conversationId, offer.ServiceId, offer.OfferId, cancellationToken);
        if (result is not { Outcome: ProposalRequestOutcome.Proposed or ProposalRequestOutcome.Repeated, ProposalId: { } proposalId })
        {
            return false;
        }

        session.Submit(request.SubmissionId, proposalId, now);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<CounterServiceList> ListServicesAsync(CancellationToken cancellationToken) =>
        new([.. (await shops.ListServicesAsync(cancellationToken))
            .OrderBy(s => s.Value.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Key)
            .Select(s => new CounterServiceResponse(s.Key, BookingTerms.From(s.Value), CustomerText.Estimate(s.Value.Estimate)))]);

    public async Task<bool> ServiceExistsAsync(Guid serviceId, CancellationToken cancellationToken) =>
        (await shops.ReadServicesAsync([serviceId], cancellationToken)).ContainsKey(serviceId);

    public static CounterStage StageOf(CounterSession session) =>
        session.IntakeCompletedAt is null ? CounterStage.Intake
        : session.HandoffReason is not null ? CounterStage.HandedToStaff
        : session.SubmissionId is null ? CounterStage.ChooseTime
        : CounterStage.Submitted;

    public async Task<CounterSessionResponse> DescribeAsync(CounterSession session, CancellationToken cancellationToken)
    {
        CounterOutcome? outcome = null;
        if (session.ProposalId is { } proposalId
            && await facts.ReadProposalOutcomeAsync(proposalId, cancellationToken) is { } facts1)
        {
            var status = facts1 switch
            {
                { State: ProposalState.Confirmed, Appointment.IsCancelled: true } => "Cancelled",
                { State: ProposalState.Confirmed } => "Confirmed",
                { State: ProposalState.Rejected } => "Rejected",
                { State: ProposalState.Superseded } => "Withdrawn",
                _ => "Pending",
            };
            outcome = new CounterOutcome(
                status,
                Booking(facts1.ServiceId, facts1.Time, facts1.Terms),
                facts1.Appointment is { } booked ? Booking(booked.ServiceId, booked.Time, booked.Terms) : null);
        }

        return new CounterSessionResponse(
            session.Id,
            session.Reference,
            StageOf(session).ToString(),
            session.HandoffReason is { } reason ? intake.HandoffText(reason) : null,
            outcome,
            session.LastActivityAt + Limits.IdleTimeout,
            session.OpenedAt + Limits.AbsoluteTimeout);
    }

    public static CounterBooking Booking(Guid serviceId, BookingInterval time, ServiceTerms terms) => new(
        serviceId, time, BookingTerms.From(terms), CustomerText.Time(time), CustomerText.Estimate(terms.Estimate));

    /// <summary>Errors that never repeat the values, which are the customer's.</summary>
    public static Dictionary<string, string[]> Validate(CounterRequestRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.SubmissionId == Guid.Empty)
        {
            errors["submissionId"] = ["A submission ID is required."];
        }

        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > NameMaxLength
            || !InboundMessageRules.IsStorable(request.Name) || request.Name.Any(char.IsControl))
        {
            errors["name"] = [$"A name of 1 to {NameMaxLength} characters is required."];
        }

        if (request.Phone is null || !Phone().IsMatch(request.Phone.Trim()) || request.Phone.Count(char.IsAsciiDigit) < 5)
        {
            errors["phone"] = ["A phone number of 5 to 30 characters, with digits, spaces, +, -, ( and ), is required."];
        }

        return errors;
    }

    public static Dictionary<string, string[]> Validate(CounterIntakeRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (!CustomerIntakeRules.IsValid(request.Device) || !InboundMessageRules.IsStorable(request.Device))
        {
            errors["device"] = [$"1 to {CustomerIntakeRules.ValueMaxLength} characters are required."];
        }

        if (!CustomerIntakeRules.IsValid(request.Problem) || !InboundMessageRules.IsStorable(request.Problem))
        {
            errors["problem"] = [$"1 to {CustomerIntakeRules.ValueMaxLength} characters are required."];
        }

        return errors;
    }

    private async Task<CounterSession?> LockOwnAsync(Guid sessionId, Guid deviceUserId, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        await db.Database.ExecuteSqlAsync(
            $"""
            SELECT 1 FROM counter_sessions
            WHERE tenant_id = {tenantId} AND id = {sessionId} AND device_user_id = {deviceUserId}
            FOR UPDATE
            """,
            cancellationToken);
        return await db.Set<CounterSession>()
            .SingleOrDefaultAsync(s => s.Id == sessionId && s.DeviceUserId == deviceUserId, cancellationToken);
    }

    /// <summary>A customer, contact and conversation of the session's own: one customer's details never meet another's.</summary>
    private async Task<Guid> AddConversationAsync(CounterSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var channel = nameof(ChannelType.Counter);
        var customerId = Guid.CreateVersion7();
        var contactId = Guid.CreateVersion7();
        var conversationId = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO customers (id, tenant_id, created_at) VALUES ({customerId}, {tenantId}, {now})", cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO customer_contacts (id, tenant_id, customer_id, channel, address)
            VALUES ({contactId}, {tenantId}, {customerId}, {channel}, {session.Reference})
            """,
            cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO conversations (id, tenant_id, contact_id, last_activity_at)
            VALUES ({conversationId}, {tenantId}, {contactId}, {now})
            """,
            cancellationToken);
        return conversationId;
    }

    private async Task AddMessageAsync(
        Guid conversationId, string providerMessageId, string text, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId;
        var channel = nameof(ChannelType.Counter);
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, provider_message_id, text, received_at)
            VALUES ({Guid.CreateVersion7()}, {tenantId}, {conversationId}, {channel}, 'Inbound', {providerMessageId}, {text}, {now})
            """,
            cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE conversations SET last_activity_at = GREATEST(last_activity_at, {now})
            WHERE tenant_id = {tenantId} AND id = {conversationId}
            """,
            cancellationToken);
    }

    private static string YesNo(bool value) => value ? "yes" : "no";

    [GeneratedRegex(@"^[0-9+\-() ]{5,30}\z")]
    private static partial Regex Phone();
}

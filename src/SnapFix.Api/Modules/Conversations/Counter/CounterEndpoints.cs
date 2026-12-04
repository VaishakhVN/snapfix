using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Identity.Contracts;

namespace SnapFix.Api.Modules.Conversations.Counter;

/// <summary>
/// The shop's counter device (ADR 0013). Only a counter device's account may call these, and it may call nothing else. A
/// session is found by its ID and the device's sign-in together; its reference never finds it.
/// </summary>
public static class CounterEndpoints
{
    public static void MapCounterEndpoints(this RouteGroupBuilder api, IHostEnvironment environment, CounterOptions options)
    {
        // The hazard texts are approved for the simulator only (ADR 0006): customers at a real counter need the review first.
        if (!options.HazardWordingReviewed && !environment.IsDevelopment() && !environment.IsEnvironment("Testing"))
        {
            throw new InvalidOperationException(
                $"{CounterOptions.SectionName}:{nameof(CounterOptions.HazardWordingReviewed)} must be set before the counter is "
                + "enabled outside Development: the hazard texts need a qualified review for real customers.");
        }

        var counter = api.MapGroup("/counter")
            .WithTags("Counter")
            .RequireAuthorization(AuthorizationPolicies.CounterDevice)
            .RequireTenant()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        counter.MapPost("/sessions", Start).WithName("StartCounterSession").ClassifyWrite(WriteKind.Other);
        counter.MapGet("/services", GetServices).WithName("GetCounterServices");
        counter.MapGet("/sessions/{id:guid}", Get)
            .WithName("GetCounterSession")
            .ProducesProblem(StatusCodes.Status404NotFound);
        counter.MapPost("/sessions/{id:guid}/intake", RecordIntake)
            .WithName("RecordCounterIntake")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound);
        counter.MapPost("/sessions/{id:guid}/times", FindTimes)
            .WithName("FindCounterTimes")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        counter.MapPost("/sessions/{id:guid}/request", Request)
            .WithName("RequestCounterAppointment")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        counter.MapPost("/sessions/{id:guid}/close", Close)
            .WithName("CloseCounterSession")
            .ClassifyWrite(WriteKind.Other)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>Starts a customer's session. The device's previous session ends now, whatever its state.</summary>
    internal static async Task<Ok<CounterSessionResponse>> Start(
        ClaimsPrincipal user, CounterSessions sessions, HttpResponse response, CancellationToken cancellationToken)
    {
        var session = await sessions.StartAsync(DeviceId(user), cancellationToken);
        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(await sessions.DescribeAsync(session, cancellationToken));
    }

    /// <summary>The services a customer can choose from.</summary>
    internal static async Task<Ok<CounterServiceList>> GetServices(
        CounterSessions sessions, HttpResponse response, CancellationToken cancellationToken)
    {
        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(await sessions.ListServicesAsync(cancellationToken));
    }

    /// <summary>The session's stage and, once submitted, what staff decided. Reading does not keep it open.</summary>
    internal static async Task<Results<Ok<CounterSessionResponse>, ProblemHttpResult>> Get(
        Guid id, ClaimsPrincipal user, CounterSessions sessions, HttpResponse response, CancellationToken cancellationToken)
    {
        if (await sessions.ReadOpenAsync(id, DeviceId(user), cancellationToken) is not { } session)
        {
            return NotFound();
        }

        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(await sessions.DescribeAsync(session, cancellationToken));
    }

    /// <summary>
    /// Records the device, the problem and the safety answers, once. A hazard, or a check that could not finish, hands the
    /// customer to staff with a fixed text; nothing can be requested then. Sending it again returns the session as it is.
    /// </summary>
    internal static async Task<Results<Ok<CounterSessionResponse>, ValidationProblem, ProblemHttpResult>> RecordIntake(
        Guid id, CounterIntakeRequest request, ClaimsPrincipal user, CounterSessions sessions, HttpResponse response,
        CancellationToken cancellationToken)
    {
        if (await sessions.LockOpenAsync(id, DeviceId(user), cancellationToken) is not { } session)
        {
            return NotFound();
        }

        response.Headers.CacheControl = "no-store";
        if (CounterSessions.StageOf(session) == CounterStage.Intake)
        {
            if (CounterSessions.Validate(request) is { Count: > 0 } errors)
            {
                return TypedResults.ValidationProblem(errors);
            }

            await sessions.RecordIntakeAsync(session, request, cancellationToken);
        }

        return TypedResults.Ok(await sessions.DescribeAsync(session, cancellationToken));
    }

    /// <summary>Offers times for a service. Only after an intake without a handoff, and before a request.</summary>
    internal static async Task<Results<Ok<CounterOfferList>, ProblemHttpResult>> FindTimes(
        Guid id, CounterTimesRequest request, ClaimsPrincipal user, CounterSessions sessions, HttpResponse response,
        CancellationToken cancellationToken)
    {
        if (await sessions.LockOpenAsync(id, DeviceId(user), cancellationToken) is not { } session)
        {
            return NotFound();
        }

        if (CounterSessions.StageOf(session) != CounterStage.ChooseTime)
        {
            return WrongStage();
        }

        if (!await sessions.ServiceExistsAsync(request.ServiceId, cancellationToken))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict, type: ProblemTypes.ServiceUnavailable,
                title: "This service is not available. Choose another.");
        }

        var offers = await sessions.OfferTimesAsync(session, request.ServiceId, request.From, cancellationToken);
        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new CounterOfferList(
            [.. offers.Select(o => new CounterOffer(o.OfferId, CounterSessions.Booking(o.ServiceId, o.Time, o.Terms)))]));
    }

    /// <summary>
    /// Asks staff for an offered time, once per session. Sending the same submission again returns the session as it is; a
    /// time that can no longer be requested is a conflict, and the customer chooses again. Nothing is booked until staff
    /// confirm.
    /// </summary>
    internal static async Task<Results<Ok<CounterSessionResponse>, ValidationProblem, ProblemHttpResult>> Request(
        Guid id, CounterRequestRequest request, ClaimsPrincipal user, CounterSessions sessions, HttpResponse response,
        CancellationToken cancellationToken)
    {
        if (await sessions.LockOpenAsync(id, DeviceId(user), cancellationToken) is not { } session)
        {
            return NotFound();
        }

        response.Headers.CacheControl = "no-store";
        if (session.SubmissionId is { } submitted)
        {
            return submitted == request.SubmissionId
                ? TypedResults.Ok(await sessions.DescribeAsync(session, cancellationToken))
                : WrongStage("A request was already submitted in this session.");
        }

        if (CounterSessions.StageOf(session) != CounterStage.ChooseTime)
        {
            return WrongStage();
        }

        if (CounterSessions.Validate(request) is { Count: > 0 } errors)
        {
            return TypedResults.ValidationProblem(errors);
        }

        if (!await sessions.RequestAsync(session, request, cancellationToken))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict, type: ProblemTypes.SlotUnavailable,
                title: "This time can no longer be requested. Choose another time.");
        }

        return TypedResults.Ok(await sessions.DescribeAsync(session, cancellationToken));
    }

    /// <summary>Ends the session. The shop keeps the request or booking. Closing it again changes nothing.</summary>
    internal static async Task<Results<NoContent, ProblemHttpResult>> Close(
        Guid id, ClaimsPrincipal user, CounterSessions sessions, CancellationToken cancellationToken) =>
        await sessions.CloseAsync(id, DeviceId(user), cancellationToken) ? TypedResults.NoContent() : NotFound();

    private static Guid DeviceId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static ProblemHttpResult NotFound() =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "This session has ended or does not exist.");

    private static ProblemHttpResult WrongStage(string title = "This session cannot do that now.") =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, type: ProblemTypes.CounterStage, title: title);
}

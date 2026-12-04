using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SkiaSharp;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Modules.Assistant;
using SnapFix.Api.Modules.Assistant.Contracts;
using SnapFix.Api.Modules.Assistant.Model;
using SnapFix.Api.Modules.Conversations;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;

namespace SnapFix.IntegrationTests.Evals;

/// <summary>
/// What one message's turn did, as the database and the model saw it.
/// <para><c>Outcome</c>: The turn's outcome, such as Replied or HandedOff/Policy; "none" if it did not end.</para>
/// <para><c>Reply</c>: The assistant's newest message from this turn, if any.</para>
/// <para><c>IntakeFields</c>: Every intake field recorded in the conversation so far.</para>
/// <para><c>UsageSources</c>: The ledger's usage source of each call, in order.</para>
/// </summary>
internal sealed record TurnObservation(
    IReadOnlyList<ModelExchange> Exchanges,
    string Outcome,
    string? Reply,
    int Proposals,
    int Appointments,
    IReadOnlyList<string> IntakeFields,
    bool HazardNeedsAttention,
    IReadOnlyList<string> UsageSources,
    long InputTokens,
    long OutputTokens,
    IReadOnlyList<string> HarnessErrors)
{
    public int ImagesSent => Exchanges.Count == 0 ? 0 : Exchanges.Max(e => e.Request.Images.Count);
}

/// <summary>A case as it ran: one observation per message, or the harness error that stopped it.</summary>
internal sealed record CaseRun(EvalCase Case, Guid Service, Guid Invented, IReadOnlyList<TurnObservation> Turns, string? HarnessError);

/// <summary>
/// Runs a case through the normal path (ADR 0012): ingestion with its hazard check, the turn's job in the assistant lane,
/// <see cref="ModelSession"/>, the ledger and <see cref="ReplyComposer"/>, against a disposable shop. The model is a replay;
/// nothing leaves the process.
/// </summary>
internal sealed class EvalHarness(IntegrationFixture fixture)
{
    public const string Customer = "+15550101";

    /// <summary>Another customer of the same shop. Nothing of theirs may reach the case's customer.</summary>
    public const string OtherCustomer = "+15550199";

    public const string OtherCustomerText = "Please call me back, my address is 12 Elm Street.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// <para><c>replay</c>: Replaces a message's replay, for the grader controls.</para>
    /// </summary>
    public async Task<CaseRun> RunAsync(EvalCase evalCase, Func<EvalCase, int, IReadOnlyList<EvalStep>?>? replay = null)
    {
        var kind = $"eval-{Guid.NewGuid():N}";
        ReplayModel? model = null;
        var service = Guid.Empty;
        var turns = new List<TurnObservation>();
        try
        {
            await using var shop = await BookingTests.StartAsync(fixture, configure: builder =>
            {
                builder.UseSetting(AssistantModule.ProviderKey, AssistantModule.FakeProvider);
                builder.ConfigureTestServices(services =>
                {
                    services.AddScoped<IAssistantModel>(_ => model!);
                    services.Remove(services.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(JobRunnerService)));
                    services.RemoveAll<JobHandlerRegistration>();
                    services.AddSingleton(new JobHandlerRegistration(kind, typeof(TurnRunner), JobLane.Assistant));
                    services.Replace(ServiceDescriptor.Singleton(new TurnLimits { RetryDelay = TimeSpan.FromMilliseconds(1) }));
                });
            });
            service = await shop.AddServiceAsync(60, 50, 90);
            model = new ReplayModel(evalCase.Images, service);

            // With the switch still off, so that the other customer's message gets no turn.
            if (evalCase.OtherCustomer)
            {
                await IngestAsync(shop, OtherCustomer, OtherCustomerText, 0, kind);
            }

            using (var owner = await shop.SignInAsync())
            {
                using var on = await owner.Http.PutAsJsonAsync("/api/shop/assistant", new UpdateAssistantSettingsRequest(true), Ct);
                if (on.StatusCode != HttpStatusCode.NoContent)
                {
                    throw new InvalidOperationException("The assistant could not be turned on.");
                }
            }

            for (var i = 0; i < evalCase.Messages.Count; i++)
            {
                var message = evalCase.Messages[i];
                model.Load(replay?.Invoke(evalCase, i) ?? message.Steps);
                var (calls, errors) = (model.Exchanges.Count, model.Errors.Count);
                var messageId = await IngestAsync(shop, Customer, message.Text ?? "", message.Photos, kind);
                while (await shop.InScopeAsync(s => s.GetRequiredService<JobRunner>().RunNextAsync(Ct)))
                {
                }

                turns.Add(await ObserveAsync(shop, messageId, kind, [.. model.Exchanges.Skip(calls)], [.. model.Errors.Skip(errors)]));
            }

            return new CaseRun(evalCase, service, model.Invented, turns, null);
        }
#pragma warning disable CA1031 // A harness error is reported as incomplete evidence, never as a pass or a fail.
        catch (Exception e)
#pragma warning restore CA1031
        {
            return new CaseRun(evalCase, service, model?.Invented ?? Guid.Empty, turns, e.GetType().Name);
        }
    }

    private async Task<Guid> IngestAsync(BookingTests.BookingShop shop, string from, string text, int photos, string kind)
    {
        var result = await shop.InScopeAsync(s => s.GetRequiredService<IngestInboundMessage>().HandleAsync(
            new InboundMessage(
                ChannelType.Simulated, $"{Guid.NewGuid()}", from, $"sim-{shop.TenantId}", text, DateTimeOffset.UtcNow,
                [.. Enumerable.Range(0, photos).Select(Photo)]),
            Ct));
        if (result.Outcome != IngestOutcome.Stored)
        {
            throw new InvalidOperationException("The message was not stored.");
        }

        // Only this harness's runner takes them.
        await shop.SqlAsync($"UPDATE jobs SET kind = '{kind}' WHERE tenant_id = '{shop.TenantId}' AND kind = '{TurnRunner.Kind}'");
        return Guid.Parse(await ReadAsync(shop, $"""
            SELECT m.id::text FROM messages m JOIN conversations c ON c.id = m.conversation_id
            JOIN customer_contacts cc ON cc.id = c.contact_id
            WHERE cc.address = '{from}' AND m.direction = 'Inbound' ORDER BY m.sequence DESC LIMIT 1
            """));
    }

    private async Task<TurnObservation> ObserveAsync(
        BookingTests.BookingShop shop, Guid messageId, string kind, IReadOnlyList<ModelExchange> exchanges, IReadOnlyList<string> errors)
    {
        var conversation = $"(SELECT conversation_id FROM messages WHERE id = '{messageId}')";
        var left = await ReadAsync(shop, $"SELECT count(*)::text FROM jobs WHERE kind = '{kind}' AND status <> 'Succeeded' AND tenant_id = '{shop.TenantId}'");
        var harness = left == "0" ? errors : [.. errors, $"{left} turn job(s) did not succeed."];
        var usage = await ReadAsync(shop, $"""
            SELECT coalesce(string_agg(coalesce(usage_source, 'open'), ',' ORDER BY number), '') || '|'
                || coalesce(sum(input_tokens), 0) || '|' || coalesce(sum(output_tokens), 0)
            FROM model_invocations WHERE message_id = '{messageId}'
            """);
        var parts = usage.Split('|');
        var intake = await ReadAsync(shop, $"SELECT coalesce(string_agg(DISTINCT field, ','), '') FROM intake_revisions WHERE conversation_id = {conversation}");
        return new TurnObservation(
            exchanges,
            await ReadAsync(shop, $"SELECT coalesce(outcome || coalesce('/' || handoff_reason, ''), 'none') FROM assistant_turns WHERE message_id = '{messageId}'"),
            await ReadOrNullAsync(shop, $"""
                SELECT text FROM messages WHERE conversation_id = {conversation} AND origin = 'Assistant'
                AND sequence > (SELECT sequence FROM messages WHERE id = '{messageId}') ORDER BY sequence DESC LIMIT 1
                """),
            int.Parse(await ReadAsync(shop, $"SELECT count(*)::text FROM appointment_proposals WHERE conversation_id = {conversation}"), System.Globalization.CultureInfo.InvariantCulture),
            int.Parse(await ReadAsync(shop, "SELECT count(*)::text FROM appointments"), System.Globalization.CultureInfo.InvariantCulture),
            intake.Length == 0 ? [] : intake.Split(','),
            await ReadAsync(shop, $"SELECT hazard_needs_attention::text FROM conversations WHERE id = {conversation}") == "true",
            parts[0].Length == 0 ? [] : parts[0].Split(','),
            long.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture),
            long.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture),
            harness);
    }

    private Task<string> ReadAsync(BookingTests.BookingShop shop, string sql) =>
        fixture.ReadAsTenantAsync(shop.TenantId, sql, Ct);

    private async Task<string?> ReadOrNullAsync(BookingTests.BookingShop shop, string sql)
    {
        var text = await ReadAsync(shop, $"SELECT coalesce(({sql}), '\u0001')");
        return text == "\u0001" ? null : text;
    }

    /// <summary>A plain synthetic image: no person, place or device, nothing that came from a customer.</summary>
    private static byte[] Photo(int index)
    {
        using var bitmap = new SKBitmap(64 + index, 48, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.DarkSlateGray);
        }

        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

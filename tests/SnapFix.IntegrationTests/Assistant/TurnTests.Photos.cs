using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using SnapFix.Api.Infrastructure.Storage;
using SnapFix.Api.Modules.Assistant;
using SnapFix.Api.Modules.Assistant.Domain;
using SnapFix.Api.Modules.Assistant.Model;
using SnapFix.Api.Modules.Conversations;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.IntegrationTests.Scheduling;

namespace SnapFix.IntegrationTests.Assistant;

/// <summary>Photos reach the model (ADR 0010): through ingestion, the real runner and Azurite, with a scripted fake.</summary>
public sealed partial class TurnTests
{
    private const string Images = "SELECT coalesce(string_agg(image_count || '/' || image_bytes, ',' ORDER BY reserved_at, number), '') FROM model_invocations";

    [Fact]
    public async Task A_photo_followed_by_a_clarifying_text_reaches_the_model_on_the_surviving_turn()
    {
        await using var turns = await StartAsync();
        var seen = Record(turns, (_, _) => Say("ask-device"));

        // Both are stored before the worker starts, so the photo's own turn is superseded.
        await ReceiveAsync(turns, "", 48);
        await ReceiveAsync(turns, "It is the screen");
        await turns.RunAllAsync();

        var request = Assert.Single(seen);
        var image = Assert.Single(request.Images);
        Assert.Equal("image/jpeg", image.MediaType);
        Assert.Equal(48, WidthOf(image));
        Assert.Equal("Discarded", await turns.OutcomesAsync(1));
        Assert.Equal("Replied", await turns.OutcomesAsync(2));

        // Only how many images and how many bytes; nothing that names the photo, in the input or in the audit.
        Assert.Equal($"1/{image.Content.Length}", await turns.ReadAsync(Images));
        var photo = await turns.ReadAsync("SELECT id::text FROM message_photos");
        Assert.DoesNotContain(photo, string.Join('|', request.Messages.Select(m => m.Text)), StringComparison.Ordinal);
        Assert.DoesNotContain(photo, await turns.ReadAsync("SELECT string_agg(row_to_json(i)::text, '') FROM model_invocations i"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Photos_a_reply_presented_are_not_sent_again_and_the_newest_three_are()
    {
        await using var turns = await StartAsync();
        var seen = Record(turns, (_, _) => Say("ask-device"));

        await ReceiveAsync(turns, "", 40, 41);
        await turns.RunAllAsync();
        await ReceiveAsync(turns, "", 42, 43, 44);
        await ReceiveAsync(turns, "", 45);
        await ReceiveAsync(turns, "Which one is worse?");
        await turns.RunAllAsync();

        Assert.Equal(2, seen.Count);
        Assert.Equal([40, 41], seen[0].Images.Select(WidthOf));

        // The newest message first, then the first photos of the one before; sent oldest first.
        Assert.Equal([42, 43, 45], seen[1].Images.Select(WidthOf));
    }

    [Theory]
    [InlineData("staff", "resume")]
    [InlineData("STOP", "START")]
    public async Task Photos_from_an_earlier_handling_or_consent_period_are_not_sent(string leave, string enter)
    {
        await using var turns = await StartAsync();
        var seen = Record(turns, (_, _) => Say("ask-device"));

        await ReceiveAsync(turns, "", 40);
        await turns.DoAsync(leave);
        await turns.DoAsync(enter);
        await ReceiveAsync(turns, "Hello again");
        await turns.RunAllAsync();

        Assert.Empty(Assert.Single(seen).Images);
    }

    [Fact]
    public async Task A_photo_is_read_only_through_its_own_message_and_conversation_and_shop()
    {
        await using var turns = await StartAsync();
        await ReceiveAsync(turns, "", 40);
        await ReceiveAsync(turns, "hi", from: "+15550199");
        var (photo, ownMessage, own, otherMessage, other) = await PhotoAndConversationsAsync(turns);
        var limits = new TurnLimits().Images;

        Task<PreparedImages> PrepareAsync(BookingTests.BookingShop shop, Guid conversation, Guid message) =>
            shop.InScopeAsync(s => s.GetRequiredService<ITurnPhotos>().PrepareAsync(conversation, [new TurnPhoto(photo, message)], limits, Ct));
        Task<IReadOnlyList<TurnPhoto>> SelectAsync(BookingTests.BookingShop shop, Guid conversation) =>
            shop.RunAsync(s => s.GetRequiredService<ITurnPhotos>().SelectAsync(conversation, [ownMessage], 3, Ct));

        Assert.Equal(PreparationFailure.None, (await PrepareAsync(turns.Shop, own, ownMessage)).Failure);
        Assert.Equal([new TurnPhoto(photo, ownMessage)], await SelectAsync(turns.Shop, own));

        // The same shop's other conversation, and the photo claimed for another message.
        Assert.Equal(PreparationFailure.Missing, (await PrepareAsync(turns.Shop, other, ownMessage)).Failure);
        Assert.Equal(PreparationFailure.Missing, (await PrepareAsync(turns.Shop, own, otherMessage)).Failure);
        Assert.Empty(await SelectAsync(turns.Shop, other));

        // Another shop, with every ID right.
        await using var stranger = await BookingTests.StartAsync(fixture);
        var found = await PrepareAsync(stranger, own, ownMessage);
        Assert.Equal(PreparationFailure.Missing, found.Failure);
        Assert.Empty(found.Images);
        Assert.Empty(await SelectAsync(stranger, own));
    }

    [Fact]
    public async Task A_photo_gone_before_it_is_prepared_hands_off_without_any_model_call()
    {
        await using var turns = await StartAsync();
        await ReceiveAsync(turns, "", 40, 41);
        await ReceiveAsync(turns, "These two");
        var photo = Guid.Parse(await turns.ReadAsync("SELECT id::text FROM message_photos WHERE position = 1"));
        await turns.Shop.InScopeAsync(async s =>
        {
            await s.GetRequiredService<BlobStore>().DeleteAsync(MessagePhoto.BlobName(turns.Shop.TenantId, photo), Ct);
            return true;
        });

        await turns.RunAllAsync();

        Assert.Equal(0, turns.Model.Calls);
        Assert.Equal("HandedOff/PhotoUnavailable", await turns.OutcomesAsync(2));
        Assert.EndsWith(General, Assert.Single(await turns.RepliesAsync()), StringComparison.Ordinal);
        Assert.Equal("", await turns.ReadAsync(Images));
    }

    [Fact]
    public async Task Images_are_reused_and_charged_in_every_call_retries_included()
    {
        await using var turns = await StartAsync(limits: new TurnLimits { RetryDelay = TimeSpan.FromMilliseconds(1) });
        var seen = Record(turns, (_, n) => n switch
        {
            1 => Call("record_intake", ("field", "Device"), ("value", "Phone")),
            2 => throw new AssistantModelException(ModelFailure.Transient, "busy"),
            _ => Say("ask-device"),
        });

        await ReceiveAsync(turns, "", 40);
        await ReceiveAsync(turns, "Cracked");
        await turns.RunAllAsync();

        Assert.Equal(3, seen.Count);
        var image = seen[0].Images[0];
        Assert.All(seen, r => Assert.True(Assert.Single(r.Images).Content.Equals(image.Content)));
        Assert.Equal(string.Join(',', Enumerable.Repeat($"1/{image.Content.Length}", 3)), await turns.ReadAsync(Images));
        Assert.Equal(
            string.Join(',', seen.Select(r => ModelSession.Measure(r) + FakeAccounting.ImageTokens)),
            await turns.ReadAsync("SELECT string_agg(reserved_input_tokens::text, ',' ORDER BY reserved_at, number) FROM model_invocations"));
    }

    [Fact]
    public async Task Without_an_image_a_photo_observation_ends_the_turn()
    {
        await using var turns = await StartAsync();
        turns.Model.Reply(Call("record_intake", ("field", "PhotoObservation"), ("value", "a cracked corner")));

        await ReceiveAsync(turns, "My screen is cracked");
        await turns.RunAllAsync();

        Assert.Equal(1, turns.Model.Calls);
        Assert.Equal("HandedOff/Policy", await turns.OutcomesAsync(1));
        Assert.Equal("0", await turns.ReadAsync("SELECT count(*)::text FROM intake_revisions"));
    }

    [Fact]
    public async Task With_an_image_a_photo_observation_stays_unverified_until_staff_correct_it()
    {
        await using var turns = await StartAsync();
        _ = Record(turns, (_, n) => n == 1
            ? Call("record_intake", ("field", "PhotoObservation"), ("value", "a cracked corner"))
            : Say("ask-device"));

        await ReceiveAsync(turns, "", 40);
        await turns.RunAllAsync();

        var conversation = Guid.Parse(await turns.ReadAsync("SELECT conversation_id::text FROM assistant_turns"));
        Task<EffectiveIntakeValue> ObservationAsync() => turns.Shop.RunAsync(async s =>
            EffectiveIntake.From(await s.GetRequiredService<IntakeLog>().ReadAsync(conversation, Ct))[IntakeField.PhotoObservation]);
        Assert.Equal(new EffectiveIntakeValue("a cracked corner", IntakeAuthor.Assistant, "a cracked corner", true), await ObservationAsync());

        await turns.Shop.RunAsync(s => s.GetRequiredService<IntakeLog>().CorrectAsync(
            conversation, IntakeField.PhotoObservation, "no crack", Guid.NewGuid(), Ct));
        Assert.Equal(new EffectiveIntakeValue("no crack", IntakeAuthor.Staff, "a cracked corner", false), await ObservationAsync());
    }

    // --- Helpers ---

    /// <summary>Answers with the script and keeps every request, in order.</summary>
    private static List<AssistantModelRequest> Record(Turns turns, Func<AssistantModelRequest, int, AssistantModelOutput> script)
    {
        var seen = new List<AssistantModelRequest>();
        turns.Model.Script = (request, n) =>
        {
            lock (seen)
            {
                seen.Add(request);
            }

            return Task.FromResult(script(request, n));
        };
        return seen;
    }

    /// <summary>A customer message with a photo of each width, 32 pixels high; the turn jobs are this test's.</summary>
    private static async Task ReceiveAsync(Turns turns, string text, params int[] widths) =>
        await ReceiveAsync(turns, text, Customer, widths);

    private static async Task ReceiveAsync(Turns turns, string text, string from, params int[] widths)
    {
        var shop = turns.Shop;
        var result = await shop.InScopeAsync(s => s.GetRequiredService<IngestInboundMessage>().HandleAsync(
            new InboundMessage(
                ChannelType.Simulated, $"{Guid.NewGuid()}", from, $"sim-{shop.TenantId}", text, DateTimeOffset.UtcNow,
                [.. widths.Select(PhotoOfWidth)]),
            Ct));
        Assert.Equal(IngestOutcome.Stored, result.Outcome);
        await turns.TakeTurnJobsAsync();
    }

    private static async Task<(Guid Photo, Guid OwnMessage, Guid Own, Guid OtherMessage, Guid Other)> PhotoAndConversationsAsync(Turns turns)
    {
        var ids = (await turns.ReadAsync(
            $"""
            SELECT p.id || ',' || m.id || ',' || m.conversation_id || ',' || o.id || ',' || o.conversation_id
            FROM message_photos p JOIN messages m ON m.id = p.message_id
            JOIN messages o ON o.conversation_id <> m.conversation_id AND o.direction = 'Inbound'
            """)).Split(',').Select(Guid.Parse).ToArray();
        return (ids[0], ids[1], ids[2], ids[3], ids[4]);
    }

    private static byte[] PhotoOfWidth(int width)
    {
        using var bitmap = new SKBitmap(width, 32, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.SteelBlue);
        }

        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static int WidthOf(ModelImage image)
    {
        using var data = SKData.CreateCopy(image.Content.Span);
        using var codec = SKCodec.Create(data);
        Assert.Equal(SKEncodedImageFormat.Jpeg, codec.EncodedFormat);
        return codec.Info.Width;
    }
}

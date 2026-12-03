using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Modules.Conversations.Photos;

namespace SnapFix.Api.Modules.Conversations.Simulator;

internal sealed record SimulatorMessage(
    IReadOnlyDictionary<string, string> Fields, IReadOnlyList<byte[]> Photos, Dictionary<string, string[]> Errors)
{
    public string Field(string name) => Fields.GetValueOrDefault(name, string.Empty);

    /// <summary>Leaves out everything that was sent, so that logging it cannot leak it.</summary>
    public override string ToString() => nameof(SimulatorMessage);
}

/// <summary>
/// Reads the multipart body part by part and stops at the first that breaks a limit. Form binding would read it all
/// before any endpoint filter runs, and buffer photos on disk. Everything is in memory, so nothing has to be cleaned up.
/// </summary>
internal static class SimulatorMessageReader
{
    public const string ProviderMessageId = "providerMessageId";
    public const string From = "from";
    public const string To = "to";
    public const string Text = "text";
    public const string Photos = "photos";

    /// <summary>The longest text needs 3 bytes for each of its UTF-16 units.</summary>
    public const int MaxFieldBytes = 3 * InboundMessageRules.TextMaxLength;

    private const int MaxBoundaryLength = 70; // RFC 2046
    private const int MaxHeaders = 8;
    private const int MaxHeaderBytes = 2 * 1024;
    private static readonly string[] FieldNames = [ProviderMessageId, From, To, Text];
    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    public static async Task<SimulatorMessage> ReadAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var fields = new Dictionary<string, string>();
        var photos = new List<byte[]>();
        if (BoundaryOf(request) is not { } boundary)
        {
            return Fail("body", "A multipart form is required.");
        }

        var reader = new MultipartReader(boundary, request.Body)
        {
            HeadersCountLimit = MaxHeaders,
            HeadersLengthLimit = MaxHeaderBytes,
        };
        try
        {
            while (await reader.ReadNextSectionAsync(cancellationToken) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                    || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase))
                {
                    return Fail("body", "The form is malformed.");
                }

                var name = HeaderUtilities.RemoveQuotes(disposition.Name).ToString();
                if (name == Photos)
                {
                    if (photos.Count == PhotoRules.MaxPerMessage)
                    {
                        return Fail(Photos, $"At most {PhotoRules.MaxPerMessage} photos can be sent with a message.");
                    }

                    if (await ReadAsync(section.Body, PhotoRules.MaxBytes, cancellationToken) is not { } photo)
                    {
                        return Fail($"photos[{photos.Count}]", PhotoError.TooManyBytes.Describe());
                    }

                    photos.Add(photo);
                }
                else if (!FieldNames.Contains(name) || fields.ContainsKey(name))
                {
                    return Fail("body", "The form has an unknown or repeated field.");
                }
                else if (await ReadAsync(section.Body, MaxFieldBytes, cancellationToken) is { } bytes)
                {
                    fields[name] = StrictUtf8.GetString(bytes);
                }
                else
                {
                    return Fail(name, "The value is too long.");
                }
            }
        }
        catch (DecoderFallbackException)
        {
            return Fail("body", "The form is not valid UTF-8.");
        }
        catch (Exception exception) when (
            exception is InvalidDataException || (exception is IOException and not BadHttpRequestException))
        {
            // Malformed, cut short, or disconnected. The exception is not logged: it may quote what was sent.
            return Fail("body", "The form is malformed.");
        }

        return new SimulatorMessage(fields, photos, []);
    }

    private static SimulatorMessage Fail(string field, string error) =>
        new(new Dictionary<string, string>(), [], new Dictionary<string, string[]> { [field] = [error] });

    private static string? BoundaryOf(HttpRequest request)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
            || !type.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var boundary = HeaderUtilities.RemoveQuotes(type.Boundary).ToString();
        return boundary.Length is > 0 and <= MaxBoundaryLength ? boundary : null;
    }

    /// <summary>Null if there is more than the limit. The rest stays unread.</summary>
    private static async Task<byte[]?> ReadAsync(Stream body, int limit, CancellationToken cancellationToken)
    {
        using var content = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (content.Length + read > limit)
            {
                return null;
            }

            content.Write(buffer, 0, read);
        }

        return content.ToArray();
    }
}

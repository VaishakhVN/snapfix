using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.WebUtilities;
using SkiaSharp;
using SnapFix.Api.Infrastructure.Storage;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Photos;
using SnapFix.UnitTests.Conversations;

// The memory measurement of ADR 0005, section 7. "serve" runs the production limits, processor and storage behind a
// route that exists only here; "generate" and "load" run in other containers, so that they are not measured.
return args switch
{
    ["generate", var directory] => Generate(directory),
    ["load-api", var url, var directory, var format, var email] => await LoadApiAsync(url, directory, format, email),
    ["load", var url, var directory, var format] => await LoadAsync(url, directory, format),
    ["load-prepare", var url, var directory, var format] => await LoadPrepareAsync(url, directory, format),
    _ => await ServeAsync(args),
};

static async Task<int> ServeAsync(string[] args)
{
    var builder = WebApplication.CreateBuilder(args);
    builder.Services.AddPhotoStore(builder.Configuration);
    builder.Services.AddPhotoRequestLimits();
    builder.Services.AddSingleton<PhotoDecodeGate>();
    builder.Services.AddSingleton(services => new PhotoProcessor(services.GetRequiredService<PhotoDecodeGate>()));
    builder.Services.AddSingleton<ModelImagePreparer>();
    var app = builder.Build();
    app.Services.GetRequiredService<PhotoStore>().Prepare(TimeProvider.System);
    app.UseRequestLimits();

    app.MapPost("/photos", async (HttpRequest request, PhotoProcessor processor, PhotoStore store, CancellationToken ct) =>
    {
        var boundary = request.ContentType!.Split("boundary=")[1].Trim('"');
        var reader = new MultipartReader(boundary, request.Body);
        var inputs = new List<byte[]>();
        while (await reader.ReadNextSectionAsync(ct) is { } section)
        {
            using var buffer = new MemoryStream();
            await section.Body.CopyToAsync(buffer, ct);
            inputs.Add(buffer.ToArray());
        }

        // As ingestion does: every photo is cleaned, and all are kept, before the first upload.
        var photos = new List<CleanPhoto>();
        foreach (var input in inputs)
        {
            var result = await processor.ProcessAsync(input, ct);
            if (result.Photo is null)
            {
                return Results.BadRequest(result.Error.ToString());
            }

            photos.Add(result.Photo);
        }

        foreach (var photo in photos)
        {
            await store.UploadAsync(MeasuredShop, Guid.NewGuid(), photo.Content, ct);
        }

        GC.KeepAlive(inputs);
        return Results.Ok(string.Join(", ", photos.Select(p => $"{p.Width}x{p.Height} {p.Content.Length}")));
    }).LimitPhotoRequests();

    // As a turn prepares its photos (TurnPhotos, ADR 0010), without the database lookup before it: one stored file at a
    // time, each dropped once its image is prepared, all images kept until the attempt ends.
    app.MapPost("/prepare", async (Guid[] names, ModelImagePreparer preparer, PhotoStore store, CancellationToken ct) =>
    {
        var limits = new ImageLimits(1568, 1_150_000, 1024 * 1024, 3 * 1024 * 1024); // TurnLimits.Images
        var images = new List<string>();
        long total = 0;
        foreach (var name in names)
        {
            var stored = await store.DownloadAsync(MeasuredShop, name, PhotoRules.MaxStoredBytes, ct);
            var image = stored is null ? null : await preparer.PrepareAsync(stored, limits, ct);
            if (image is null)
            {
                return Results.BadRequest(name);
            }

            total += image.Content.Length;
            images.Add($"{image.Width}x{image.Height} {image.Content.Length}");
        }

        return total <= limits.BytesPerAttempt ? Results.Ok(string.Join(", ", images)) : Results.BadRequest(total);
    });

    app.MapGet("/memory", () => string.Create(
        CultureInfo.InvariantCulture,
        $"peak {Read("memory.peak") / 1048576.0:F0} MiB, limit {Read("memory.max") / 1048576.0:F0} MiB, "
        + $"{File.ReadAllText("/sys/fs/cgroup/memory.events").ReplaceLineEndings(" ")}"));
    await app.RunAsync();
    return 0;

    static long Read(string file) => long.Parse(File.ReadAllText($"/sys/fs/cgroup/{file}"), CultureInfo.InvariantCulture);
}

// One photo per format: 39.9 megapixels, just under 10 MB, stored on its side.
static int Generate(string directory)
{
    const int width = 7296;
    const int height = 5472;
    foreach (var format in (SKEncodedImageFormat[])[SKEncodedImageFormat.Jpeg, SKEncodedImageFormat.Png, SKEncodedImageFormat.Webp])
    {
        // More noise makes a larger file: look for the most that fits.
        var (low, high, best) = (0, 256, Array.Empty<byte>());
        while (low < high)
        {
            var noise = (low + high + 1) / 2;
            var photo = TestPhotos.WithMetadata(format, Encode(format, width, height, noise), orientation: 6);
            if (photo.Length <= PhotoRules.MaxBytes)
            {
                (low, best) = (noise, photo);
            }
            else
            {
                high = noise - 1;
            }
        }

        File.WriteAllBytes(Path.Combine(directory, $"{format.ToString().ToLowerInvariant()}.bin"), best);
        Console.WriteLine($"{format}: {width}x{height}, {best.Length} bytes, noise {low}/256");
    }

    return 0;
}

static byte[] Encode(SKEncodedImageFormat format, int width, int height, int noise)
{
    var random = new Random(1);
    using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
    var pixels = MemoryMarshal.Cast<byte, uint>(bitmap.GetPixelSpan());
    for (var i = 0; i < pixels.Length; i++)
    {
        // Smooth, with noise in a share of the blocks.
        var isNoise = (((i % width) >> 4) * 31 + ((i / width) >> 4) * 17) % 256 < noise;
        pixels[i] = isNoise ? 0xFF000000 | (uint)random.Next(1 << 24) : 0xFF000000 | (uint)(((i % width) >> 5) & 0xFF);
    }

    using var map = bitmap.PeekPixels();
    using var data = map.Encode(format, 90);
    return data!.ToArray();
}

static async Task<int> LoadAsync(string url, string directory, string format)
{
    using var client = new HttpClient { BaseAddress = new Uri(url), Timeout = TimeSpan.FromMinutes(5) };
    var photo = await File.ReadAllBytesAsync(Path.Combine(directory, $"{format}.bin"));
    for (var attempt = 0; attempt < 60; attempt++)
    {
        try
        {
            await client.GetAsync(new Uri("/memory", UriKind.Relative));
            break;
        }
        catch (HttpRequestException)
        {
            await Task.Delay(500);
        }
    }

    for (var round = 1; round <= 3; round++)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            using var content = new MultipartFormDataContent();
            for (var i = 0; i < 3; i++)
            {
                content.Add(new ByteArrayContent(photo), "photos", $"{i}");
            }

            using var response = await client.PostAsync(new Uri("/photos", UriKind.Relative), content);
            return $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}";
        }));
        Console.WriteLine($"{format} round {round}, {watch.Elapsed.TotalSeconds:F0} s: {string.Join(" | ", responses)}");
    }

    Console.WriteLine($"{format}: {await client.GetStringAsync(new Uri("/memory", UriKind.Relative))}");
    return 0;
}

// Both assistant slots prepare three stored photos at once, while one photo request is ingested (ADR 0010). The stored
// files are cleaned and uploaded here, in the loading container, so that only preparing is measured.
static async Task<int> LoadPrepareAsync(string url, string directory, string format)
{
    var storage = new ConfigurationBuilder().AddEnvironmentVariables().Build().GetSection("Photos").Get<PhotoStoreOptions>()!;
    var store = new PhotoStore(Microsoft.Extensions.Options.Options.Create(storage));
    using var gate = new PhotoDecodeGate();
    var input = await File.ReadAllBytesAsync(Path.Combine(directory, $"{format}.bin"));
    var clean = (await new PhotoProcessor(gate).ProcessAsync(input, CancellationToken.None)).Photo!;
    Console.WriteLine($"{format}: stored {clean.Width}x{clean.Height}, {clean.Content.Length} bytes");

    using var client = new HttpClient { BaseAddress = new Uri(url), Timeout = TimeSpan.FromMinutes(5) };
    for (var attempt = 0; attempt < 60; attempt++)
    {
        try
        {
            await client.GetAsync(new Uri("/memory", UriKind.Relative));
            break;
        }
        catch (HttpRequestException)
        {
            await Task.Delay(500);
        }
    }

    var succeeded = true;
    for (var round = 1; round <= 3; round++)
    {
        var slots = new List<Guid[]>();
        for (var slot = 0; slot < 2; slot++)
        {
            var names = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
            foreach (var name in names)
            {
                await store.UploadAsync(MeasuredShop, name, clean.Content, CancellationToken.None);
            }

            slots.Add(names);
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var prepared = slots.Select(async names =>
        {
            using var response = await client.PostAsJsonAsync(new Uri("/prepare", UriKind.Relative), names);
            return $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}";
        });
        var ingested = Task.Run(async () =>
        {
            using var content = new MultipartFormDataContent();
            for (var i = 0; i < 3; i++)
            {
                content.Add(new ByteArrayContent(input), "photos", $"{i}");
            }

            using var response = await client.PostAsync(new Uri("/photos", UriKind.Relative), content);
            return $"{(int)response.StatusCode} ingested";
        });
        var results = await Task.WhenAll([.. prepared, ingested]);
        succeeded &= results.All(r => r.StartsWith("200", StringComparison.Ordinal));
        Console.WriteLine($"{format} round {round}, {watch.Elapsed.TotalSeconds:F0} s: {string.Join(" | ", results)}");
    }

    Console.WriteLine($"{format}: {await client.GetStringAsync(new Uri("/memory", UriKind.Relative))}");
    return succeeded ? 0 : 1;
}

// Through the real API: sign-in, antiforgery, database, storage. The password comes from the environment.
static async Task<int> LoadApiAsync(string url, string directory, string format, string email)
{
    using var client = new HttpClient(new HttpClientHandler { UseCookies = false })
    {
        BaseAddress = new Uri(url),
        Timeout = TimeSpan.FromMinutes(5),
    };
    var photo = await File.ReadAllBytesAsync(Path.Combine(directory, $"{format}.bin"));
    var cookies = new Dictionary<string, string>();
    await RefreshTokenAsync();
    using (var login = await SendAsync(HttpMethod.Post, "/api/auth/login", JsonContent.Create(new
    {
        email,
        password = Environment.GetEnvironmentVariable("SEED_OWNER_PASSWORD"),
    })))
    {
        login.EnsureSuccessStatusCode();
    }

    await RefreshTokenAsync();
    using var endpoints = await SendAsync(HttpMethod.Get, "/api/simulator/endpoints");
    var to = (await endpoints.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>())[0].GetProperty("address").GetString()!;

    var succeeded = true;
    for (var round = 1; round <= 3; round++)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var statuses = await Task.WhenAll(Enumerable.Range(0, 2).Select(async i =>
        {
            using var content = new MultipartFormDataContent
            {
                { new StringContent(Guid.NewGuid().ToString()), "providerMessageId" },
                { new StringContent($"+1555010{i}"), "from" },
                { new StringContent(to), "to" },
            };
            for (var n = 0; n < 3; n++)
            {
                content.Add(new ByteArrayContent(photo), "photos", $"{n}");
            }

            using var response = await SendAsync(HttpMethod.Post, "/api/simulator/messages", content);
            return (int)response.StatusCode;
        }));
        succeeded &= statuses.All(s => s == 201);
        Console.WriteLine($"{format} round {round}, {watch.Elapsed.TotalSeconds:F0} s: {string.Join(", ", statuses)}");
    }

    return succeeded ? 0 : 1;

    async Task RefreshTokenAsync()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/auth/antiforgery");
        var token = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        client.DefaultRequestHeaders.Remove("X-XSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-XSRF-TOKEN", token.GetProperty("token").GetString());
    }

    async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (cookies.Count > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", cookies.Select(c => $"{c.Key}={c.Value}")));
        }

        var response = await client.SendAsync(request);
        foreach (var cookie in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
        {
            var pair = cookie.Split(';')[0].Split('=', 2);
            cookies[pair[0]] = pair[1];
        }

        return response;
    }
}

/// <summary>The shop the measurement stores its photos under: an ID of its own, never a real shop's.</summary>
internal partial class Program
{
    private static readonly Guid MeasuredShop = new("00000000-0000-0000-0000-00000000f00d");
}

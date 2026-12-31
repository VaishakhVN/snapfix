using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Conversations.Contracts;
using SnapFix.Api.Modules.Conversations.Simulator;
using SnapFix.Api.Modules.Identity.Contracts;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

/// <summary>Sending as a customer. The upload tests use a real Kestrel server, because a test server has no sockets.</summary>
public sealed class SimulatorTests(IntegrationFixture fixture)
{
    private const string Path = "/api/simulator/messages";
    private const string Boundary = "----snapfix";
    private static readonly byte[] Png = CreatePng();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_message_with_photos_is_stored_once()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        foreach (var email in new[] { shop.OwnerEmail, await shop.AddStaffAsync(fixture.Api.Services) })
        {
            using var client = fixture.Api.CreateApiClient();
            await client.SignInAsync(email, shop.OwnerPassword, Ct);
            var id = $"{Guid.NewGuid()}";

            using var first = await client.Http.PostAsync(Path, Form(shop, id, "héllo 📱", Png, Png, Png), Ct);
            using var again = await client.Http.PostAsync(Path, Form(shop, id, "other"), Ct);

            Assert.Equal((HttpStatusCode.Created, HttpStatusCode.OK), (first.StatusCode, again.StatusCode));
            var stored = (await first.Content.ReadFromJsonAsync<SimulatorMessageResponse>(Ct))!;
            Assert.Equal(new SimulatorMessageResponse(stored.MessageId, true), await again.Content.ReadFromJsonAsync<SimulatorMessageResponse>(Ct));
            var conversation = (await client.Http.GetFromJsonAsync<ConversationPage>("/api/conversations", Ct))!.Items.Single();
            Assert.Equal(("héllo 📱", 3), (conversation.LatestMessage!.Text, conversation.LatestMessage.PhotoCount));
            var message = (await client.Http.GetFromJsonAsync<MessagePage>($"/api/conversations/{conversation.Id}/messages", Ct))!.Items[0];
            using var photo = await client.Http.GetAsync($"/api/conversations/{conversation.Id}/photos/{message.Photos[0].Id}", Ct);
            Assert.Equal(HttpStatusCode.OK, photo.StatusCode);
        }
    }

    [Fact]
    public async Task A_provider_ID_that_another_contact_used_leads_to_no_message()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = await SignInAsync(shop);
        using var first = await client.Http.PostAsync(Path, Form(shop, "same", "a"), Ct);
        using var second = await client.Http.PostAsync(Path, Form(shop, "same", "b", from: "+15550177"), Ct);

        Assert.Equal(new SimulatorMessageResponse(null, true), await second.Content.ReadFromJsonAsync<SimulatorMessageResponse>(Ct));
    }

    [Fact]
    public async Task Another_shops_endpoint_and_an_unknown_one_look_the_same()
    {
        var a = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var b = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = await SignInAsync(a);

        using var other = await client.Http.PostAsync(Path, Form(b, "1", "x"), Ct);
        using var unknown = await client.Http.PostAsync(Path, Form(a, "1", "x", to: "sim-nothing"), Ct);

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (other.StatusCode, unknown.StatusCode));
        Assert.Equal(await TitleAsync(other), await TitleAsync(unknown));
        Assert.Equal("0", await fixture.ReadAsTenantAsync(b.TenantId, "SELECT count(*)::text FROM messages", Ct));
    }

    [Fact]
    public async Task Sending_needs_a_sign_in()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = fixture.Api.CreateApiClient();
        await client.RefreshAntiforgeryTokenAsync(Ct);

        using var response = await client.Http.PostAsync(Path, Form(shop, "1", "x"), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Sending_needs_a_shop()
    {
        await using var api = new ShoplessApi(fixture.AppConnectionString());
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = api.CreateApiClient();
        await client.SignInAsync(shop, Ct);

        using var response = await client.Http.PostAsync(Path, Form(shop, "1", "x"), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>The fourth photo never ends, so an answer proves that it was not waited for.</summary>
    [Fact]
    public async Task A_fourth_photo_is_refused_without_reading_it()
    {
        await using var server = await KestrelServer.StartAsync(fixture);
        var start = server.Form(("photos", Png), ("photos", Png), ("photos", Png), ("photos", Png))[..^40];

        using (var upload = await server.OpenAsync("Content-Length: 100000\r\n"))
        {
            await upload.WriteAsync(start);
            Assert.StartsWith("HTTP/1.1 400", await upload.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20), Ct), StringComparison.Ordinal);
        }

        await server.AssertSlotIsFreeAsync("fourth photo");
    }

    [Fact]
    public async Task Without_the_flag_the_simulator_does_not_exist()
    {
        await using var api = new SnapFixApiFactory(
            fixture.AppConnectionString(), new Dictionary<string, string> { ["Simulator:Enabled"] = "false" });
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = api.CreateApiClient();
        await client.SignInAsync(shop, Ct);

        Assert.DoesNotContain(
            api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(),
            e => e.RoutePattern.RawText!.Contains("simulator", StringComparison.Ordinal));
        using var post = await client.Http.PostAsync(Path, Form(shop, "1", "x"), Ct);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        foreach (var path in new[] { "endpoints", "contacts", $"contacts/{Guid.NewGuid()}/deliveries" })
        {
            using var response = await client.Http.GetAsync($"/api/simulator/{path}", Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.False((await client.Http.GetFromJsonAsync<SessionResponse>("/api/auth/me", Ct))!.SimulatorEnabled);
        using var on = await SignInAsync(shop);
        Assert.True((await on.Http.GetFromJsonAsync<SessionResponse>("/api/auth/me", Ct))!.SimulatorEnabled);
    }

    /// <summary>There is only one slot, so after each bad request a good one proves that it was given back.</summary>
    [Fact]
    public async Task Every_kind_of_bad_request_is_refused_and_gives_back_its_slot()
    {
        await using var server = await KestrelServer.StartAsync(fixture);
        var big = new byte[(10 * 1024 * 1024) + 1];
        (string Name, string ContentType, byte[] Body, int Status)[] cases =
        [
            ("no body", Multipart, [], 400),
            ("not multipart", "application/json", "{}"u8.ToArray(), 404), // no such route for this type
            ("no boundary", "multipart/form-data", Body(("text", "x"u8.ToArray())), 400),
            ("long boundary", $"multipart/form-data; boundary={new string('b', 71)}", Body(("text", "x"u8.ToArray())), 400),
            ("other boundary", "multipart/form-data; boundary=other", Body(("text", "x"u8.ToArray())), 400),
            ("cut short", Multipart, Body(("photos", Png))[..^30], 400),
            ("cut in headers", Multipart, "------snapfix\r\nContent-Disp"u8.ToArray(), 400),
            ("no disposition", Multipart, "------snapfix\r\nX: y\r\n\r\nx\r\n------snapfix--\r\n"u8.ToArray(), 400),
            ("header too long", Multipart, Encoding.ASCII.GetBytes($"------snapfix\r\nX: {new string('y', 4096)}\r\n\r\nx\r\n------snapfix--\r\n"), 400),
            ("too many headers", Multipart, Encoding.ASCII.GetBytes($"------snapfix\r\n{string.Concat(Enumerable.Range(0, 20).Select(i => $"X{i}: y\r\n"))}\r\nx\r\n------snapfix--\r\n"), 400),
            ("unknown field", Multipart, Body(("other", "x"u8.ToArray())), 400),
            ("repeated field", Multipart, Body(("text", "x"u8.ToArray()), ("text", "x"u8.ToArray())), 400),
            ("long field", Multipart, Body(("text", new byte[SimulatorMessageReader.MaxFieldBytes + 1])), 400),
            ("not UTF-8", Multipart, Body(("text", [0xC3, 0x28])), 400),
            ("photo too large", Multipart, Body(("photos", big)), 400),
            ("four photos", Multipart, Body(("photos", Png), ("photos", Png), ("photos", Png), ("photos", Png)), 400),
            ("not a photo", Multipart, server.Form(("photos", "GIF89a"u8.ToArray())), 400),
            ("damaged photo", Multipart, server.Form(("photos", Png[..40])), 400),
            ("nothing in it", Multipart, server.Form(), 400),
        ];

        foreach (var (name, contentType, body, status) in cases)
        {
            using var response = await server.PostAsync(contentType, body);
            Assert.True(status == (int)response.StatusCode, $"{name}: {response.StatusCode}");
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            await server.AssertSlotIsFreeAsync(name);
        }
    }

    [Fact]
    public async Task A_body_that_declares_too_much_is_refused_and_gives_back_its_slot()
    {
        await using var server = await KestrelServer.StartAsync(fixture);

        using (var declared = await server.OpenAsync($"Content-Length: {PhotoRequestLimits.MaxBodyBytes + 1}\r\n"))
        {
            await AssertRefusedAsync(declared, 413);
        }

        await server.AssertSlotIsFreeAsync("declared");
    }

    /// <summary>The body never ends and declares no length. What was sent is not a form, so it is refused unread.</summary>
    [Theory]
    [InlineData(4 * 1024)]
    [InlineData(64 * 1024)]
    public async Task A_chunked_body_is_refused_without_its_end_and_gives_back_its_slot(int sent)
    {
        await using var server = await KestrelServer.StartAsync(fixture);

        using (var chunked = await server.OpenAsync("Transfer-Encoding: chunked\r\n"))
        {
            await chunked.WriteAsync(Encoding.ASCII.GetBytes($"{PhotoRequestLimits.MaxBodyBytes + 1:x}\r\n"));
            await chunked.WriteAsync(new byte[sent]);
            await AssertRefusedAsync(chunked, 400);
        }

        await server.AssertSlotIsFreeAsync("chunked");
    }

    /// <summary>The client pools connections, so without the header its next request could be lost.</summary>
    [Fact]
    public async Task Only_a_refusal_with_an_unread_body_closes_the_connection()
    {
        await using var server = await KestrelServer.StartAsync(fixture);
        for (var i = 0; i < 5; i++)
        {
            using (var unread = await server.PostAsync(Multipart, new byte[1024 * 1024]))
            {
                Assert.Equal((HttpStatusCode.BadRequest, (bool?)true), (unread.StatusCode, unread.Headers.ConnectionClose));
            }

            await server.AssertSlotIsFreeAsync("unread");
        }

        using var stored = await server.PostAsync(Multipart, server.Form(("text", "x"u8.ToArray())));
        using var cutShort = await server.PostAsync(Multipart, Body(("photos", Png))[..^30]); // read to its end, then refused
        using var invalid = await server.PostAsync(Multipart, server.Form());

        Assert.Equal((HttpStatusCode.Created, (bool?)null), (stored.StatusCode, stored.Headers.ConnectionClose));
        Assert.Equal((HttpStatusCode.BadRequest, (bool?)null), (cutShort.StatusCode, cutShort.Headers.ConnectionClose));
        Assert.Equal((HttpStatusCode.BadRequest, (bool?)null), (invalid.StatusCode, invalid.Headers.ConnectionClose));
    }

    [Theory]
    [InlineData("1.1", true)]
    [InlineData("2.0", false)]
    public async Task The_connection_is_closed_only_in_the_protocol_that_allows_it(string version, bool closes)
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = await SignInAsync(shop);
        using var request = new HttpRequestMessage(HttpMethod.Post, Path)
        {
            Version = new Version(version),
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(new byte[1024 * 1024]),
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Type", Multipart);

        using var response = await client.Http.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(closes, response.Headers.Contains("Connection"));
    }

    [Fact]
    public async Task A_client_that_disconnects_gives_back_its_slot_and_stores_nothing()
    {
        await using var server = await KestrelServer.StartAsync(fixture);
        var body = server.Form(("photos", Png), ("photos", Png));
        foreach (var sent in new[] { 0, 100, body.Length - 60 })
        {
            using (var upload = await server.OpenAsync($"Content-Length: {body.Length}\r\n"))
            {
                await upload.WriteAsync(body.AsMemory(0, sent));
                await Task.Delay(200, Ct); // being read
                upload.Abort();
            }

            await server.AssertSlotIsFreeAsync($"disconnected after {sent}");
        }

        Assert.Equal("0", await fixture.ReadAsTenantAsync(server.Shop.TenantId, "SELECT count(*)::text FROM message_photos", Ct));
    }

    /// <summary>The time limit, shortened. The same setting cancels any other photo request.</summary>
    [Fact]
    public async Task An_upload_that_takes_too_long_is_cancelled_and_gives_back_its_slot()
    {
        await using var server = await KestrelServer.StartAsync(fixture, TimeSpan.FromSeconds(1));

        using (var upload = await server.OpenAsync("Content-Length: 100000\r\n"))
        {
            await upload.WriteAsync("------snapfix\r\n"u8.ToArray());
            Assert.StartsWith("HTTP/1.1 408", await upload.ReadLineAsync(), StringComparison.Ordinal);
        }

        await server.AssertSlotIsFreeAsync("timeout");
    }

    [Fact]
    public async Task A_waiting_request_that_is_abandoned_leaves_the_queue()
    {
        await using var server = await KestrelServer.StartAsync(fixture);
        using var active = await server.OpenAsync("Content-Length: 100\r\n");
        await Task.Delay(300, Ct);
        for (var i = 0; i < 2 * PhotoRequestLimits.MaxWaiting; i++)
        {
            using var waiting = await server.OpenAsync("Content-Length: 100\r\n");
            await Task.Delay(50, Ct);
            waiting.Abort();
            await Task.Delay(50, Ct);
        }

        var next = server.PostAsync(Multipart, server.Form(("text", "x"u8.ToArray())));
        await Task.Delay(300, Ct);
        Assert.False(next.IsCompleted); // waits for the only slot, rather than being refused
        active.Abort();
        using var response = await next.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    /// <summary>The body is never sent, so an answer proves that it was not waited for.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("X-XSRF-TOKEN: \r\n")]
    [InlineData("X-XSRF-TOKEN: wrong\r\n")]
    public async Task Without_a_valid_antiforgery_header_the_body_is_not_read(string header)
    {
        await using var server = await KestrelServer.StartAsync(fixture);

        using var upload = await server.OpenAsync($"Content-Length: 100000\r\n{header}", antiforgery: false);

        Assert.StartsWith("HTTP/1.1 400", await upload.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10), Ct), StringComparison.Ordinal);
        await server.AssertSlotIsFreeAsync(header);
    }

    [Fact]
    public async Task A_token_in_the_form_does_not_count()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = await SignInAsync(shop);
        var token = (await client.Http.GetFromJsonAsync<AntiforgeryTokenResponse>("/api/auth/antiforgery", Ct))!;
        client.RemoveAntiforgeryToken();
        using var form = Form(shop, "1", "x");
        form.Add(new StringContent(token.Token), "__RequestVerificationToken");

        using var response = await client.Http.PostAsync(Path, form, Ct);

        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(AntiforgeryValidationFilter.ProblemType, problem.GetProperty("type").GetString());
    }

    /// <summary>Each write route, with and without the header. What else is wrong with the request does not matter.</summary>
    [Fact]
    public async Task Every_write_route_needs_the_antiforgery_header_and_accepts_a_valid_one()
    {
        var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        using var client = await SignInAsync(shop);
        using var device = fixture.Api.CreateApiClient(); // only a counter device gets as far as the counter's check
        await device.SignInAsync(await shop.AddCounterDeviceAsync(fixture.Api.Services), shop.OwnerPassword, Ct);
        var routes = fixture.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<WriteClassification>() is not null
                && e.Metadata.GetMetadata<IHttpMethodMetadata>() is { HttpMethods.Count: > 0 })
            .OrderBy(e => e.RoutePattern.RawText!.Contains("logout", StringComparison.Ordinal)) // last: it ends the session
            .ToList();
        Assert.True(routes.Count > 10);

        client.RemoveAntiforgeryToken();
        device.RemoveAntiforgeryToken();

        // Binds for every route, so that each gets as far as the check.
        const string bodyForAll = """
            {"email":"nobody@example.test","password":"x","name":"","timeZone":"","currency":null,"locale":"","capacity":1,
             "version":1,"periods":[],"firstDate":"2026-12-03","lastDate":"2026-12-03","startMinute":null,"endMinute":null,
             "durationMinutes":30,"priceMin":null,"priceMax":null,"clientMessageId":"00000000-0000-0000-0000-000000000000","text":"",
             "serviceId":"00000000-0000-0000-0000-000000000000","startsAt":"2026-12-03T10:00:00Z","endsAt":"2026-12-03T11:00:00Z",
             "terms":{"name":"","durationMinutes":1,"estimateKind":"","estimateMin":null,"estimateMax":null,"estimateCurrency":null},
             "acceptsChanges":false,"acknowledgesNoMessage":false,"enabled":false,"value":null,
             "device":"","problem":"","urgentSigns":false,"batteryProblem":false,"liquidContact":false,"from":null,"phone":"",
             "submissionId":"00000000-0000-0000-0000-000000000000","offerId":"00000000-0000-0000-0000-000000000000",
             "expectedVersion":1,"counterDeviceUserId":"00000000-0000-0000-0000-000000000000","decision":"","digest":"",
             "partId":"00000000-0000-0000-0000-000000000000","quantity":1,"unitCost":0,"reason":"","sku":"","reorderLevel":null}
            """;
        foreach (var withHeader in new[] { false, true })
        {
            foreach (var route in routes)
            {
                using var request = new HttpRequestMessage(
                    new HttpMethod(route.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods[0]),
                    System.Text.RegularExpressions.Regex.Replace(route.RoutePattern.RawText!, @"\{[^}]+\}", $"{Guid.NewGuid()}"));
                request.Content = route.RoutePattern.RawText!.Contains("simulator", StringComparison.Ordinal)
                    ? Form(shop, "1", "")
                    : new StringContent(bodyForAll, Encoding.UTF8, "application/json");
                var sender = route.RoutePattern.RawText!.StartsWith("/api/counter", StringComparison.Ordinal) ? device : client;
                using var response = await sender.Http.SendAsync(request, Ct);
                var text = await response.Content.ReadAsStringAsync(Ct);
                Assert.NotEqual(HttpStatusCode.InternalServerError, response.StatusCode);
                Assert.True(
                    withHeader != text.Contains(AntiforgeryValidationFilter.ProblemType, StringComparison.Ordinal)
                    && (withHeader || response.StatusCode == HttpStatusCode.BadRequest),
                    $"{route.DisplayName}, header {withHeader}: {response.StatusCode} {text}");
            }

            await client.RefreshAntiforgeryTokenAsync(Ct);
            await device.RefreshAntiforgeryTokenAsync(Ct);
        }
    }

    private static async Task AssertRefusedAsync(RawUpload upload, int status)
    {
        var head = await upload.ReadHeadAsync().WaitAsync(TimeSpan.FromSeconds(20), Ct);
        Assert.StartsWith($"HTTP/1.1 {status}", head, StringComparison.Ordinal);
        Assert.Contains("\r\nConnection: close\r\n", head, StringComparison.OrdinalIgnoreCase);
    }

    private const string Multipart = $"multipart/form-data; boundary={Boundary}";

    private static async Task<string?> TitleAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("title").GetString();

    private static MultipartFormDataContent Form(
        TestShop shop, string id, string text, params byte[][] photos) => Form(shop, id, text, "+15550100", $"sim-{shop.TenantId}", photos);

    private static MultipartFormDataContent Form(TestShop shop, string id, string text, string? from = null, string? to = null) =>
        Form(shop, id, text, from ?? "+15550100", to ?? $"sim-{shop.TenantId}", []);

    private static MultipartFormDataContent Form(TestShop shop, string id, string text, string from, string to, byte[][] photos)
    {
        _ = shop;
        var form = new MultipartFormDataContent
        {
            { new StringContent(id), "providerMessageId" },
            { new StringContent(from), "from" },
            { new StringContent(to), "to" },
            { new StringContent(text), "text" },
        };
        foreach (var photo in photos)
        {
            form.Add(new ByteArrayContent(photo), "photos", "../../evil.png");
        }

        return form;
    }

    private static byte[] Body(params (string Name, byte[] Value)[] parts)
    {
        using var stream = new MemoryStream();
        foreach (var (name, value) in parts)
        {
            stream.Write(Encoding.ASCII.GetBytes($"--{Boundary}\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n"));
            stream.Write(value);
            stream.Write("\r\n"u8);
        }

        stream.Write(Encoding.ASCII.GetBytes($"--{Boundary}--\r\n"));
        return stream.ToArray();
    }

    private static byte[] CreatePng()
    {
        using var bitmap = new SKBitmap(40, 30);
        bitmap.Erase(SKColors.Teal);
        using var pixels = bitmap.PeekPixels();
        using var data = pixels.Encode(SKEncodedImageFormat.Png, 100);
        return data!.ToArray();
    }

    private async Task<ApiClient> SignInAsync(TestShop shop)
    {
        var client = fixture.Api.CreateApiClient();
        await client.SignInAsync(shop, Ct);
        return client;
    }

    /// <summary>The API on a real socket over http, so its Secure cookies are sent by hand.</summary>
    private sealed class KestrelServer : IAsyncDisposable
    {
        private readonly SnapFixApiFactory _api;
        private readonly HttpClient _http;
        private readonly string _cookies;
        private readonly string _token;

        private KestrelServer(SnapFixApiFactory api, HttpClient http, TestShop shop, string cookies, string token)
        {
            (_api, _http, Shop, _cookies, _token) = (api, http, shop, cookies, token);
        }

        public TestShop Shop { get; }

        public static async Task<KestrelServer> StartAsync(IntegrationFixture fixture, TimeSpan? timeout = null)
        {
            var api = new TimedApi(fixture.AppConnectionString(), timeout);
            api.UseKestrel(0);
            api.StartServer();
            var shop = await TestShop.CreateAsync(fixture.Api.Services, Ct);
            var http = new HttpClient(new SocketsHttpHandler { UseCookies = false }) { BaseAddress = api.ClientOptions.BaseAddress };
            var cookies = new Dictionary<string, string>();

            var token = await TokenAsync();
            using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login"))
            {
                request.Headers.Add("Cookie", Header());
                request.Headers.Add(AntiforgeryValidationFilter.HeaderName, token);
                request.Content = JsonContent.Create(new LoginRequest(shop.OwnerEmail, shop.OwnerPassword));
                using var response = await http.SendAsync(request, Ct);
                response.EnsureSuccessStatusCode();
                Keep(response);
            }

            token = await TokenAsync();
            return new KestrelServer(api, http, shop, Header(), token);

            string Header() => string.Join("; ", cookies.Select(c => $"{c.Key}={c.Value}"));

            void Keep(HttpResponseMessage response)
            {
                foreach (var cookie in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
                {
                    var pair = cookie.Split(';')[0].Split('=', 2);
                    cookies[pair[0]] = pair[1];
                }
            }

            async Task<string> TokenAsync()
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/antiforgery");
                if (cookies.Count > 0)
                {
                    request.Headers.Add("Cookie", Header());
                }

                using var response = await http.SendAsync(request, Ct);
                Keep(response);
                return (await response.Content.ReadFromJsonAsync<AntiforgeryTokenResponse>(Ct))!.Token;
            }
        }

        /// <summary>Valid fields, and these parts.</summary>
        public byte[] Form(params (string Name, byte[] Value)[] parts) => Body(
        [
            ("providerMessageId", Encoding.ASCII.GetBytes($"{Guid.NewGuid()}")),
            ("from", "+15550100"u8.ToArray()),
            ("to", Encoding.ASCII.GetBytes($"sim-{Shop.TenantId}")),
            .. parts,
        ]);

        public async Task<HttpResponseMessage> PostAsync(string contentType, byte[] body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Path) { Content = new ByteArrayContent(body) };
            request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            return await SendAsync(request);
        }

        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
        {
            request.Headers.Add("Cookie", _cookies);
            request.Headers.Add(AntiforgeryValidationFilter.HeaderName, _token);
            return _http.SendAsync(request, Ct);
        }

        public async Task AssertSlotIsFreeAsync(string after)
        {
            var sending = PostAsync(Multipart, Form(("text", "x"u8.ToArray())));
            Assert.True(await Task.WhenAny(sending, Task.Delay(TimeSpan.FromSeconds(20), Ct)) == sending, $"No slot: {after}");
            using var response = await sending;
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"{after}: {response.StatusCode}");
        }

        /// <summary>Sends only the request's head.</summary>
        public async Task<RawUpload> OpenAsync(string headers, bool antiforgery = true)
        {
            var client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", _http.BaseAddress!.Port, Ct);
            var token = antiforgery ? $"{AntiforgeryValidationFilter.HeaderName}: {_token}\r\n" : "";
            await client.GetStream().WriteAsync(
                Encoding.ASCII.GetBytes(
                    $"POST {Path} HTTP/1.1\r\nHost: localhost\r\nCookie: {_cookies}\r\nContent-Type: {Multipart}\r\n{token}{headers}\r\n"),
                Ct);
            return new RawUpload(client);
        }

        public async ValueTask DisposeAsync()
        {
            _http.Dispose();
            await _api.DisposeAsync();
        }
    }

    private sealed class RawUpload(TcpClient client) : IDisposable
    {
        public ValueTask WriteAsync(ReadOnlyMemory<byte> bytes) => client.GetStream().WriteAsync(bytes, Ct);

        public async Task<string> ReadLineAsync()
        {
            using var reader = new StreamReader(client.GetStream(), leaveOpen: true);
            return await reader.ReadLineAsync(Ct) ?? "";
        }

        /// <summary>The status line and headers.</summary>
        public async Task<string> ReadHeadAsync()
        {
            using var reader = new StreamReader(client.GetStream(), leaveOpen: true);
            var head = new StringBuilder();
            while (await reader.ReadLineAsync(Ct) is { Length: > 0 } line)
            {
                head.Append(line).Append("\r\n");
            }

            return head.ToString();
        }

        /// <summary>Resets the connection.</summary>
        public void Abort()
        {
            client.LingerState = new LingerOption(true, 0);
            client.Close();
        }

        public void Dispose() => client.Dispose();
    }

    private sealed class TimedApi(string connectionString, TimeSpan? timeout) : SnapFixApiFactory(
        connectionString, new Dictionary<string, string> { ["Security:AllowAntiforgeryOverHttp"] = "true" })
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            if (timeout is { } shorter)
            {
                builder.ConfigureTestServices(services => services.AddRequestTimeouts(o => o.AddPolicy(
                    PhotoRequestLimits.Policy,
                    new Microsoft.AspNetCore.Http.Timeouts.RequestTimeoutPolicy
                    {
                        Timeout = shorter,
                        TimeoutStatusCode = StatusCodes.Status408RequestTimeout,
                    })));
            }
        }
    }

    /// <summary>Takes the claim that names the shop from signed-in users.</summary>
    private sealed class ShoplessApi(string connectionString) : SnapFixApiFactory(connectionString)
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddScoped<IClaimsTransformation, WithoutShop>());
        }

        private sealed class WithoutShop : IClaimsTransformation
        {
            public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal) => Task.FromResult(new ClaimsPrincipal(
                principal.Identities.Select(i => new ClaimsIdentity(
                    i.Claims.Where(c => c.Type != TenantResolutionMiddleware.TenantClaimType),
                    i.AuthenticationType,
                    i.NameClaimType,
                    i.RoleClaimType))));
        }
    }
}

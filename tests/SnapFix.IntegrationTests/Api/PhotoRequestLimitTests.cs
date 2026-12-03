using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SnapFix.Api.Infrastructure.Web;

namespace SnapFix.IntegrationTests.Api;

/// <summary>
/// The limits on a server of their own, because the API's upload route comes in PR 5. Its handler stands for
/// everything a photo request does: binding the body, decoding and opening a transaction.
/// </summary>
public sealed class PhotoRequestLimitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task One_runs_ten_wait_untouched_and_the_rest_are_refused()
    {
        var release = new SemaphoreSlim(0);
        var started = new ConcurrentQueue<int>();
        var most = 0;
        var active = 0;
        await using var app = await StartAsync(async (HttpContext http) =>
        {
            started.Enqueue(1);
            most = Math.Max(most, Interlocked.Increment(ref active));
            await http.Request.Body.CopyToAsync(Stream.Null, http.RequestAborted);
            await release.WaitAsync(http.RequestAborted);
            Interlocked.Decrement(ref active);
        });
        using var client = app.GetTestClient();
        client.Timeout = TimeSpan.FromSeconds(10); // a broken limit must fail, not hang

        // One after another, so that the order of arrival is known.
        var requests = new List<Task<HttpResponseMessage>>();
        for (var i = 0; i < 11; i++)
        {
            requests.Add(client.PostAsync(new Uri("/photos", UriKind.Relative), new ByteArrayContent([1]), Ct));
            await Task.Delay(50, Ct);
        }

        using (var refused = await client.PostAsync(new Uri("/photos", UriKind.Relative), new ByteArrayContent([1]), Ct))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        }

        Assert.Single(started);
        Assert.DoesNotContain(requests, r => r.IsCompleted);
        release.Release(11);
        foreach (var response in await Task.WhenAll(requests))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            response.Dispose();
        }

        Assert.Equal(11, started.Count);
        Assert.Equal(1, most);
    }

    [Fact]
    public async Task A_request_is_cancelled_after_its_time_and_gives_back_its_slot()
    {
        await using var app = await StartAsync(
            http => http.Request.Query.ContainsKey("hang") ? Task.Delay(Timeout.Infinite, http.RequestAborted) : Task.CompletedTask,
            TimeSpan.FromMilliseconds(300));
        using var client = app.GetTestClient();

        var hanging = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => client.PostAsync(new Uri("/photos?hang", UriKind.Relative), null, Ct)));
        using var next = await client.PostAsync(new Uri("/photos", UriKind.Relative), null, Ct);

        Assert.All(hanging, r => Assert.Equal(HttpStatusCode.RequestTimeout, r.StatusCode));
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    }

    [Fact]
    public async Task The_time_and_body_size_are_the_agreed_ones()
    {
        await using var app = await StartAsync(_ => Task.CompletedTask);
        var endpoint = app.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints.Single();

        Assert.Equal(TimeSpan.FromMinutes(2), app.Services.GetRequiredService<IOptions<RequestTimeoutOptions>>().Value.Policies[PhotoRequestLimits.Policy].Timeout);
        var size = endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata>()?.MaxRequestBodySize;
        Assert.True(size > 3 * 10 * 1024 * 1024);
    }

    private static async Task<WebApplication> StartAsync(RequestDelegate handler, TimeSpan? timeout = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSnapFixRateLimiting(builder.Configuration);
        builder.Services.AddPhotoRequestLimits();
        if (timeout is { } shorter)
        {
            builder.Services.AddRequestTimeouts(o => o.AddPolicy(
                PhotoRequestLimits.Policy,
                new RequestTimeoutPolicy { Timeout = shorter, TimeoutStatusCode = StatusCodes.Status408RequestTimeout }));
        }

        var app = builder.Build();
        app.UseRouting();
        app.UseRequestLimits();
        app.MapPost("/photos", handler).LimitPhotoRequests();
        await app.StartAsync(Ct);
        return app;
    }
}

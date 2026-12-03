using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Jobs;

[assembly: HostingStartup(typeof(CrashHostingStartup))]

namespace SnapFix.IntegrationTests.Jobs;

/// <summary>Kills a real API process in the middle of a job and lets a second one recover it.</summary>
public sealed class JobCrashTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("handling")] // before the final writes
    [InlineData("completing")] // after the final writes, before the commit
    public async Task A_killed_process_leaves_a_job_that_another_process_finishes_once(string crashPoint)
    {
        await using var jobs = await JobHarness.CreateAsync(fixture);
        var id = await jobs.EnqueueAsync();

        using (var first = ApiProcess.Start(fixture, jobs.Kind, crashPoint))
        {
            await first.WaitForLineAsync($"REACHED {crashPoint}");
            first.Kill();
        }

        var abandoned = await jobs.ReadAsync(id);
        Assert.Equal(("Running", 1, true), (abandoned.Status, abandoned.Attempts, abandoned.HasLease));
        Assert.Equal(1, await jobs.CapacityAsync()); // uncommitted writes were rolled back

        using (var second = ApiProcess.Start(fixture, jobs.Kind, "none"))
        {
            await second.WaitForLineAsync("REACHED completing");
            await WaitUntilAsync(async () => (await jobs.ReadAsync(id)).Status == "Succeeded");
            second.Kill();
        }

        Assert.Equal(2, (await jobs.ReadAsync(id)).Attempts);
        Assert.Equal(2, await jobs.CapacityAsync()); // written exactly once
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail("The job was not finished in time.");
    }

    /// <summary>The real API program in a process of its own, with one extra handler from this assembly.</summary>
    private sealed class ApiProcess : IDisposable
    {
        private readonly Process _process;
        private readonly ConcurrentQueue<string> _output = new();

        private ApiProcess(Process process) => _process = process;

        public static ApiProcess Start(IntegrationFixture fixture, string kind, string crashPoint)
        {
            var directory = AppContext.BaseDirectory;
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = directory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in new[]
                     {
                         "exec",
                         "--depsfile", Path.Combine(directory, "SnapFix.IntegrationTests.deps.json"),
                         "--runtimeconfig", Path.Combine(directory, "SnapFix.Api.runtimeconfig.json"),
                         Path.Combine(directory, "SnapFix.Api.dll"),
                     })
            {
                start.ArgumentList.Add(argument);
            }

            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Testing";
            start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
            start.Environment["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"] = "SnapFix.IntegrationTests";
            start.Environment["ConnectionStrings__Database"] = fixture.AppConnectionString();
            foreach (var (key, value) in IntegrationFixture.StorageSettings)
            {
                start.Environment[key.Replace(":", "__", StringComparison.Ordinal)] = value;
            }

            start.Environment["Jobs__Lease"] = "00:00:08";
            start.Environment["Jobs__HandlerTimeout"] = "00:00:04";
            start.Environment["Jobs__PollInterval"] = "00:00:00.100";
            start.Environment[CrashHostingStartup.KindVariable] = kind;
            start.Environment[CrashHostingStartup.CrashPointVariable] = crashPoint;

            var api = new ApiProcess(new Process { StartInfo = start });
            api._process.OutputDataReceived += (_, e) => api._output.Enqueue(e.Data ?? string.Empty);
            api._process.ErrorDataReceived += (_, e) => api._output.Enqueue(e.Data ?? string.Empty);
            Assert.True(api._process.Start());
            api._process.BeginOutputReadLine();
            api._process.BeginErrorReadLine();
            return api;
        }

        public async Task WaitForLineAsync(string line)
        {
            for (var i = 0; i < 600; i++)
            {
                if (_output.Contains(line))
                {
                    return;
                }

                Assert.False(_process.HasExited, $"The API stopped early:\n{string.Join('\n', _output)}");
                await Task.Delay(50, Ct);
            }

            Assert.Fail($"The API never printed \"{line}\":\n{string.Join('\n', _output)}");
        }

        /// <summary>No shutdown code runs, as in a crash.</summary>
        public void Kill()
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit();
        }

        public void Dispose()
        {
            if (!_process.HasExited)
            {
                Kill();
            }

            _process.Dispose();
        }
    }
}

/// <summary>Adds the crashing handler when the API runs in a process started by <see cref="JobCrashTests"/>.</summary>
public sealed class CrashHostingStartup : IHostingStartup
{
    internal const string KindVariable = "SNAPFIX_TEST_JOB_KIND";
    internal const string CrashPointVariable = "SNAPFIX_TEST_CRASH_POINT";

    public void Configure(IWebHostBuilder builder)
    {
        if (Environment.GetEnvironmentVariable(KindVariable) is { } kind)
        {
            builder.ConfigureServices(services => services.AddJobHandler<CrashHandler>(kind));
        }
    }
}

internal sealed class CrashHandler(AppDbContext db) : IJobHandler
{
    public async Task<JobCompletion> HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        await ReachAsync("handling");
        return async ct =>
        {
            await db.ShopProfiles.ExecuteUpdateAsync(s => s.SetProperty(p => p.Capacity, p => p.Capacity + 1), ct);
            await ReachAsync("completing");
        };
    }

    public Task<JobCompletion> DeadLetterAsync(JobContext job, CancellationToken cancellationToken) =>
        Task.FromResult<JobCompletion>(_ => Task.CompletedTask);

    private static async Task ReachAsync(string point)
    {
        await Console.Out.WriteLineAsync($"REACHED {point}");
        if (Environment.GetEnvironmentVariable(CrashHostingStartup.CrashPointVariable) == point)
        {
            await Task.Delay(Timeout.Infinite, CancellationToken.None); // until the process is killed
        }
    }
}

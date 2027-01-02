using Npgsql;

namespace SnapFix.IntegrationTests.Fixtures;

/// <summary>Reads and writes past the API, as the app role inside a tenant's transaction.</summary>
internal static class TenantDatabase
{
    /// <summary>A connection with an open transaction for the tenant. Disposing it rolls back.</summary>
    public static async Task<NpgsqlConnection> OpenTenantTransactionAsync(
        this IntegrationFixture fixture, Guid tenantId, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(fixture.AppConnectionString());
        await connection.OpenAsync(cancellationToken);
        await connection.ExecuteAsync("BEGIN", cancellationToken);
        await using var command = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true)", connection);
        command.Parameters.AddWithValue("tenant", tenantId.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken);
        return connection;
    }

    public static async Task<string> ReadAsTenantAsync(
        this IntegrationFixture fixture, Guid tenantId, string sql, CancellationToken cancellationToken)
    {
        await using var connection = await fixture.OpenTenantTransactionAsync(tenantId, cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    public static async Task ExecuteAsync(
        this NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Waits until PostgreSQL reports a session blocked by this one, so a race is not left to timing.</summary>
    public static async Task WaitUntilBlockedByAsync(
        this IntegrationFixture fixture, NpgsqlConnection blocker, Task request, CancellationToken cancellationToken)
    {
        await using var observer = new NpgsqlConnection(fixture.AppConnectionString());
        await observer.OpenAsync(cancellationToken);
        for (var attempt = 0; attempt < 200; attempt++)
        {
            await using var command = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE @pid = ANY (pg_blocking_pids(pid)))", observer);
            command.Parameters.AddWithValue("pid", blocker.ProcessID);
            if ((bool)(await command.ExecuteScalarAsync(cancellationToken))!)
            {
                return;
            }

            Assert.False(request.IsCompleted, "The request finished without waiting for the row lock.");
            await Task.Delay(25, cancellationToken);
        }

        Assert.Fail("The request never waited for the row lock.");
    }

    /// <summary>
    /// Waits until at least <paramref name="expected"/> sessions are queued behind the blocker, and returns their process IDs. Each request
    /// must still be running while it waits. The wait is bounded, so a request that never reaches the lock fails the test.
    /// </summary>
    public static async Task<int[]> WaitUntilQueuedAsync(
        this IntegrationFixture fixture, int blocker, int expected, CancellationToken cancellationToken, params Task[] requests)
    {
        await using var observer = new NpgsqlConnection(fixture.AppConnectionString());
        await observer.OpenAsync(cancellationToken);
        for (var attempt = 0; attempt < 400; attempt++)
        {
            var waiting = await WaitersAsync(observer, blocker, cancellationToken);
            if (waiting.Length >= expected)
            {
                return waiting;
            }

            foreach (var request in requests)
            {
                Assert.False(request.IsCompleted, "A request finished without waiting for the lock it was meant to wait for.");
            }

            await Task.Delay(25, cancellationToken);
        }

        Assert.Fail($"Expected {expected} request(s) to wait for session {blocker}, but they did not.");
        return [];
    }

    /// <summary>
    /// The sessions queued behind the blocker, directly or through another queued session. PostgreSQL makes a second waiter for a row wait
    /// on the first waiter, so it reports the first one, not the holder, as its blocker.
    /// </summary>
    private static async Task<int[]> WaitersAsync(NpgsqlConnection observer, int blocker, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            WITH RECURSIVE waiters AS (
                SELECT pid FROM pg_stat_activity WHERE @blocker = ANY (pg_blocking_pids(pid))
                UNION
                SELECT a.pid FROM pg_stat_activity a JOIN waiters w ON w.pid = ANY (pg_blocking_pids(a.pid))
            )
            SELECT pid FROM waiters ORDER BY pid
            """,
            observer);
        command.Parameters.AddWithValue("blocker", blocker);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var pids = new List<int>();
        while (await reader.ReadAsync(cancellationToken))
        {
            pids.Add(reader.GetInt32(0));
        }

        return [.. pids];
    }
}

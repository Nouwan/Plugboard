using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Plugboard.Events.Tests;

internal abstract class Database : IAsyncDisposable
{
    public abstract Task StartAsync();

    public abstract void Configure(DbContextOptionsBuilder options);

    public abstract ValueTask DisposeAsync();
}

[SetUpFixture]
internal sealed class DatabaseServers
{
    [OneTimeTearDown]
    public async Task StopAsync()
    {
        await SqlServerDatabase.StopServerAsync();
        await PostgresDatabase.StopServerAsync();
    }
}
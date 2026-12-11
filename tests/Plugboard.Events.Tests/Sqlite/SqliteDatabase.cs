using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Plugboard.Events.Tests;

internal sealed class SqliteDatabase : IDatabase
{
    private readonly SqliteConnection _keepAlive =
        new($"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False");

    public Task StartAsync() => _keepAlive.OpenAsync();

    public void Configure(DbContextOptionsBuilder options) => options.UseSqlite(_keepAlive.ConnectionString);

    public ValueTask DisposeAsync() => _keepAlive.DisposeAsync();
}
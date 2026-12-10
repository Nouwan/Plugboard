using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Plugboard.Events.Tests;

internal sealed class SqliteDatabase : Database
{
    private readonly SqliteConnection _keepAlive = new($"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False");

    public override Task StartAsync() => _keepAlive.OpenAsync();

    public override void Configure(DbContextOptionsBuilder options) => options.UseSqlite(_keepAlive.ConnectionString);

    public override ValueTask DisposeAsync() => _keepAlive.DisposeAsync();
}
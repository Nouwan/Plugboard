using Microsoft.EntityFrameworkCore;

namespace Plugboard.Events.Tests;

internal interface IDatabase : IAsyncDisposable
{
    Task StartAsync();
    void Configure(DbContextOptionsBuilder options);
}
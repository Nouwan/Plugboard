using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Plugboard.Events.Tests;

internal sealed class PostgresDatabase : IDatabase
{
    private static readonly Lazy<Task<PostgreSqlContainer>> Server = new(StartServerAsync);

    private string _connectionString = "";

    public static async Task StopServerAsync()
    {
        if (Server.IsValueCreated)
        {
            PostgreSqlContainer server = await Server.Value;
            await server.DisposeAsync();
        }
    }

    public async Task StartAsync()
    {
        PostgreSqlContainer server = await Server.Value;
        _connectionString = new NpgsqlConnectionStringBuilder(server.GetConnectionString())
            { Database = $"plugboard_{Guid.NewGuid():N}" }.ConnectionString;
    }

    public void Configure(DbContextOptionsBuilder options) => options.UseNpgsql(_connectionString);

    public async ValueTask DisposeAsync()
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    private static async Task<PostgreSqlContainer> StartServerAsync()
    {
        PostgreSqlContainer server = new PostgreSqlBuilder("postgres:17").Build();
        await server.StartAsync();
        return server;
    }
}
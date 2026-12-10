using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Plugboard.Events.Tests;

internal sealed class PostgresDatabase : Database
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

    public override async Task StartAsync()
    {
        PostgreSqlContainer server = await Server.Value;
        _connectionString = new NpgsqlConnectionStringBuilder(server.GetConnectionString()) { Database = $"plugboard_{Guid.NewGuid():N}" }.ConnectionString;
    }

    public override void Configure(DbContextOptionsBuilder options) => options.UseNpgsql(_connectionString);

    public override async ValueTask DisposeAsync()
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
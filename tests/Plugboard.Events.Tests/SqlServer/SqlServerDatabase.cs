using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Testcontainers.MsSql;

namespace Plugboard.Events.Tests;

internal sealed class SqlServerDatabase : Database
{
    private static readonly Lazy<Task<MsSqlContainer>> Server = new(StartServerAsync);

    private string _connectionString = "";

    public static async Task StopServerAsync()
    {
        if (Server.IsValueCreated)
        {
            MsSqlContainer server = await Server.Value;
            await server.DisposeAsync();
        }
    }

    public override async Task StartAsync()
    {
        MsSqlContainer server = await Server.Value;
        _connectionString = new SqlConnectionStringBuilder(server.GetConnectionString()) { InitialCatalog = $"plugboard_{Guid.NewGuid():N}" }.ConnectionString;
    }

    public override void Configure(DbContextOptionsBuilder options) => options.UseSqlServer(_connectionString);

    public override async ValueTask DisposeAsync()
    {
        await using var connection = new SqlConnection(_connectionString);
        SqlConnection.ClearPool(connection);
    }

    private static async Task<MsSqlContainer> StartServerAsync()
    {
        MsSqlContainer server = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
        await server.StartAsync();
        return server;
    }
}
using NUnit.Framework;

namespace Plugboard.Events.Tests;

[SetUpFixture]
internal sealed class DatabaseFixture
{
    [OneTimeTearDown]
    public async Task StopAsync()
    {
        await SqlServerDatabase.StopServerAsync();
        await PostgresDatabase.StopServerAsync();
    }
}
namespace Plugboard.Events;

internal interface ISubscriber
{
    Task RunAsync(CancellationToken stoppingToken);
}
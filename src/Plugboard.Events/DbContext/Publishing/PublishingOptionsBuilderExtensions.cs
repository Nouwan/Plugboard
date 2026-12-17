using Microsoft.EntityFrameworkCore;

namespace Plugboard.Events;

internal static class PublishingOptionsBuilderExtensions
{
    internal static DbContextOptionsBuilder AddEventPublishing(this DbContextOptionsBuilder builder, PublishingContextInterceptor saves,
        PublishingTransactionInterceptor transactions) =>
        builder.AddInterceptors(saves, transactions);
}
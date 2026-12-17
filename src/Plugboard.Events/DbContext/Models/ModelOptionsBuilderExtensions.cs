using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Plugboard.Events;

internal static class ModelOptionsBuilderExtensions
{
    internal static DbContextOptionsBuilder AddEventTableConventions(this DbContextOptionsBuilder builder, bool owner)
    {
        ((IDbContextOptionsBuilderInfrastructure)builder).AddOrUpdateExtension(new EventsOptionsExtension(owner));
        return builder;
    }
}
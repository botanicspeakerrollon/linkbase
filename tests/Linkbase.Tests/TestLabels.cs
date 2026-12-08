using Linkbase.Core.Security;
using Linkbase.Data;
using Linkbase.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace Linkbase.Tests;

// Default labels as a deployment configures them, for tests that write without the app's own context factory.
internal static class TestLabels
{
    // What appsettings.Development.json gives a model, so tests of an example model see what a developer does.
    public static ModelDefaultLabels Shipped(string modelKey) =>
        new DefaultLabels(new ConfigurationBuilder().AddJsonFile(RepoPaths.Resolve("src/Linkbase/appsettings.Development.json")).Build()).For(modelKey);

    // Settings written as "Types:Thing:Level" and so on, below Security:DefaultLabels:test.
    public static ModelDefaultLabels Configured(params (string Key, string Value)[] settings) =>
        new DefaultLabels(new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => KeyValuePair.Create($"{DefaultLabels.Section}:test:{s.Key}", (string?)s.Value)))
            .Build()).For("test");

    // The same database as another factory, writing with these defaults.
    public static IDbContextFactory<LinkbaseDbContext> With(this IDbContextFactory<LinkbaseDbContext> factory, ModelDefaultLabels defaults) =>
        new Defaulting(factory, defaults);

    private sealed class Defaulting(IDbContextFactory<LinkbaseDbContext> inner, ModelDefaultLabels defaults) : IDbContextFactory<LinkbaseDbContext>
    {
        public LinkbaseDbContext CreateDbContext()
        {
            using var db = inner.CreateDbContext();
            var options = (DbContextOptions<LinkbaseDbContext>)db.GetService<IDbContextOptions>();
            return new LinkbaseDbContext(options) { DefaultLabels = defaults };
        }
    }
}

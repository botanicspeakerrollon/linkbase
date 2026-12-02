using Linkbase.Core;
using Linkbase.Core.Models;
using Linkbase.Core.Records;
using Linkbase.Core.Security;
using Linkbase.Core.Upload;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Linkbase.Tests;

// Attaching a file to a record: the label is checked against the person's own grants and goes to the destination, the file is kept
// in a destination, in the database, in both or in neither (feature off), and the record lists it. See docs/requirements.md INT-6.
[Trait("Category", "Database")]
public sealed class UploadTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class Factory(string connectionString) : IDbContextFactory<LinkbaseDbContext>
    {
        public LinkbaseDbContext CreateDbContext() => new(new DbContextOptionsBuilder<LinkbaseDbContext>().UseNpgsql(connectionString).Options);
    }

    private sealed class Resolver(ModelSecurity security, string? user) : IViewerResolver
    {
        private readonly ViewerDirectory _directory = ViewerDirectory.Create(security);
        public async ValueTask<Viewer> ResolveAsync(ModelSecurity _, CancellationToken cancellationToken = default) =>
            await _directory.ResolveAsync(user, cancellationToken);
    }

    private sealed class Fake(bool succeed = true) : IFileDestination
    {
        public bool GivesReference { get; set; } = true;
        public int Fetched { get; private set; }

        public Task<FetchedFile?> FetchAsync(string reference, int maxBytes, CancellationToken cancellationToken)
        {
            Fetched++;
            return Task.FromResult<FetchedFile?>(new FetchedFile("served.csv", "text/csv", Data));
        }

        public string Id => "fake";
        public string Name => "Fake place";
        public List<UploadRequest> Sent { get; } = [];

        public Task<UploadResult> SendAsync(UploadRequest request, CancellationToken cancellationToken)
        {
            Sent.Add(request);
            return Task.FromResult(succeed ? new UploadResult(true, "200", GivesReference ? "ref-" + Sent.Count : null) : new UploadResult(false, "The address answered 500."));
        }
    }

    private async Task<(UploadService Service, Fake Destination, Factory Db, RecordRepository Records)> ArrangeAsync(
        string user, Dictionary<string, string?>? settings = null, bool succeed = true, bool withDestination = true)
    {
        var db = new Factory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(db, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        var labels = new LabelRepository(db);
        var security = (await labels.SettingsAsync())!;
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).AddInMemoryCollection(new Dictionary<string, string?> { ["Security:User"] = user }).Build();
        var records = new RecordRepository(db, RecordHooks.None, FieldPolicy.Unrestricted);
        var catalog = new ModelCatalog(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Linkbase"] = "Host=x" }).Build(), Linkbase.Domains.RegisteredDomains.Registry);
        var fake = new Fake(succeed);
        IFileDestination[] destinations = withDestination ? [fake] : [];
        var service = ServiceFor(db, withDestination ? fake : null, user, settings);
        return (service, fake, db, records);
    }

    private static UploadService ServiceFor(Factory db, IFileDestination? destination, string user, Dictionary<string, string?>? settings = null)
    {
        var labels = new LabelRepository(db);
        var security = labels.SettingsAsync().GetAwaiter().GetResult()!;
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).AddInMemoryCollection(new Dictionary<string, string?> { ["Security:User"] = user }).Build();
        var catalog = new ModelCatalog(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Linkbase"] = "Host=x" }).Build(), Linkbase.Domains.RegisteredDomains.Registry);
        return new UploadService(destination is null ? [] : [destination], config, db, labels, new Resolver(security, user),
            new ConfiguredUserAccessor(config), new CurrentModel(catalog, Linkbase.Domains.RegisteredDomains.Registry));
    }

    private static readonly byte[] Data = "a,b\n1,2\n"u8.ToArray();

    private static async Task<string> GreenleafAsync(Factory db)
    {
        await using var context = db.CreateDbContext();
        return await context.Nodes.Where(n => n.Name.ToLower().Contains("greenleaf")).Select(n => n.Id).SingleAsync();
    }

    [Fact]
    public async Task A_label_the_person_holds_travels_with_the_file_and_is_logged()
    {
        var (service, fake, db, _) = await ArrangeAsync("ava.lindqvist");
        var id = await GreenleafAsync(db);
        var label = new LabelValue("internal", ["Design"], ["Harbourline"]);

        var outcome = await service.AttachAsync(id, "plan.csv", "text/csv", Data, null, label);

        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.Equal(label, fake.Sent.Single().Label);
        Assert.Equal(id, fake.Sent.Single().AttachedTo.Id);
        Assert.Equal("ava.lindqvist", fake.Sent.Single().SentBy);
        var file = Assert.Single(await service.AttachmentsAsync(id));
        Assert.Equal(("plan.csv", "ava.lindqvist", "internal; any of Design; all of Harbourline", false), (file.FileName, file.SentBy, file.Label, file.InDatabase));
    }

    [Theory]
    [InlineData("confidential", null, null)]
    [InlineData("internal", "Engineering", null)]
    [InlineData("internal", null, "Greenleaf")]
    [InlineData("secret", null, null)]
    [InlineData(null, "Nonsense", null)]
    public async Task A_label_above_the_persons_own_grants_or_outside_the_model_is_refused_and_nothing_is_sent(string? level, string? anyOf, string? allOf)
    {
        var (service, fake, db, _) = await ArrangeAsync("ava.lindqvist");
        var id = await GreenleafAsync(db);

        var outcome = await service.AttachAsync(id, "plan.csv", "text/csv", Data, null,
            new LabelValue(level, anyOf is null ? [] : [anyOf], allOf is null ? [] : [allOf]));

        Assert.False(outcome.Succeeded);
        Assert.Empty(fake.Sent);
        Assert.Empty(await service.AttachmentsAsync(id));
    }

    [Fact]
    public async Task Each_switch_works_on_its_own_and_with_them_off_the_file_just_goes_and_nothing_is_listed()
    {
        var (service, fake, db, _) = await ArrangeAsync("ava.lindqvist", new() { ["Upload:SendLabel"] = "false", ["Upload:KeepLog"] = "false" });
        var id = await GreenleafAsync(db);

        var outcome = await service.AttachAsync(id, "plan.csv", "text/csv", Data, null, new LabelValue("internal", [], []));

        Assert.True(outcome.Succeeded);
        Assert.Null(fake.Sent.Single().Label);
        Assert.False((await service.OptionsAsync()).CanLabel);
        Assert.Empty(await service.AttachmentsAsync(id));
    }

    [Fact]
    public async Task A_record_lists_its_attachments_and_each_is_fetched_on_demand_from_the_destination()
    {
        var (service, fake, db, _) = await ArrangeAsync("sam.partner");
        var id = await GreenleafAsync(db);
        await service.AttachAsync(id, "order.csv", "text/csv", Data, null, null);
        fake.GivesReference = false;
        await service.AttachAsync(id, "note.csv", "text/csv", Data, null, null);

        var files = await service.AttachmentsAsync(id);

        Assert.Equal(["note.csv", "order.csv"], files.Select(f => f.FileName));
        Assert.Equal([false, true], files.Select(f => f.CanFetch));
        Assert.Empty(await service.AttachmentsAsync("client:nope"));
        var got = await service.FetchAsync(files[1].Id);
        Assert.Equal("served.csv", got!.FileName);
        Assert.Equal(Data, got.Content);
        Assert.Null(await service.FetchAsync(files[0].Id));
        Assert.Equal(1, fake.Fetched);
    }

    [Fact]
    public async Task A_file_kept_in_the_database_alone_is_listed_and_served_without_any_destination()
    {
        var (service, _, db, _) = await ArrangeAsync("sam.partner", new() { ["Upload:Store:Database"] = "true" }, withDestination: false);
        var id = await GreenleafAsync(db);

        var outcome = await service.AttachAsync(id, "order.csv", "text/csv", Data, null, null);

        Assert.True(outcome.Succeeded, outcome.Message);
        var file = Assert.Single(await service.AttachmentsAsync(id));
        Assert.True(file.InDatabase && file.CanFetch && file.Destination is null);
        var got = await service.FetchAsync(file.Id);
        Assert.Equal(("order.csv", "text/csv"), (got!.FileName, got.ContentType));
        Assert.Equal(Data, got.Content);
    }

    [Fact]
    public async Task A_file_kept_in_both_is_sent_and_stored_and_is_served_from_the_database()
    {
        var (service, fake, db, _) = await ArrangeAsync("sam.partner", new() { ["Upload:Store:Database"] = "true", ["Upload:KeepLog"] = "false" });
        var id = await GreenleafAsync(db);

        var outcome = await service.AttachAsync(id, "order.csv", "text/csv", Data, null, null);

        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.Single(fake.Sent);
        var file = Assert.Single(await service.AttachmentsAsync(id));
        Assert.True(file.InDatabase);
        Assert.Equal(Data, (await service.FetchAsync(file.Id))!.Content);
        Assert.Equal(0, fake.Fetched);
    }

    [Fact]
    public async Task With_both_on_a_person_can_choose_to_keep_it_here_only()
    {
        var (service, fake, db, _) = await ArrangeAsync("sam.partner", new() { ["Upload:Store:Database"] = "true" });
        var id = await GreenleafAsync(db);

        var outcome = await service.AttachAsync(id, "order.csv", "text/csv", Data, "", null);

        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.Empty(fake.Sent);
        Assert.True((await service.AttachmentsAsync(id)).Single().InDatabase);
    }

    [Fact]
    public async Task A_failed_send_still_keeps_a_file_stored_in_the_database_and_says_so()
    {
        var (service, _, db, _) = await ArrangeAsync("sam.partner", new() { ["Upload:Store:Database"] = "true" }, succeed: false);
        var id = await GreenleafAsync(db);

        var outcome = await service.AttachAsync(id, "order.csv", "text/csv", Data, null, null);

        Assert.True(outcome.Succeeded);
        Assert.Contains("500", outcome.Message, StringComparison.Ordinal);
        Assert.Single(await service.AttachmentsAsync(id));
    }

    [Fact]
    public async Task A_file_labelled_above_the_viewer_is_not_listed_and_cannot_be_fetched_even_from_the_database()
    {
        var (sender, fake, db, _) = await ArrangeAsync("sam.partner", new() { ["Upload:Store:Database"] = "true" });
        var id = await GreenleafAsync(db);
        var secret = await sender.AttachAsync(id, "fees.csv", "text/csv", Data, null, new LabelValue("confidential", [], []));
        Assert.True(secret.Succeeded, secret.Message);
        await sender.AttachAsync(id, "plain.csv", "text/csv", Data, null, null);

        var junior = ServiceFor(db, fake, "ava.lindqvist", new() { ["Upload:Store:Database"] = "true" });

        Assert.Equal(["fees.csv", "plain.csv"], (await sender.AttachmentsAsync(id)).Select(f => f.FileName).Order());
        Assert.Equal(["plain.csv"], (await junior.AttachmentsAsync(id)).Select(f => f.FileName));
        var hidden = (await sender.AttachmentsAsync(id)).Single(f => f.FileName == "fees.csv");
        Assert.Null(await junior.FetchAsync(hidden.Id));
    }

    [Fact]
    public async Task Attaching_to_a_record_that_is_not_there_is_refused_and_nothing_is_sent()
    {
        var (service, fake, _, _) = await ArrangeAsync("sam.partner");

        var outcome = await service.AttachAsync("client:nope", "order.csv", "text/csv", Data, null, null);

        Assert.False(outcome.Succeeded);
        Assert.Empty(fake.Sent);
    }

    [Fact]
    public async Task A_failed_send_to_a_destination_alone_is_reported_and_logged()
    {
        var (service, _, db, _) = await ArrangeAsync("sam.partner", succeed: false);
        var id = await GreenleafAsync(db);

        var outcome = await service.AttachAsync(id, "brief.csv", "text/csv", Data, null, null);

        Assert.False(outcome.Succeeded);
        Assert.Contains("500", outcome.Message, StringComparison.Ordinal);
        await using var context = db.CreateDbContext();
        Assert.False((await context.UploadLogs.SingleAsync()).Succeeded);
        Assert.Empty(await service.AttachmentsAsync(id));
    }

    [Fact]
    public async Task An_empty_or_oversized_file_is_refused()
    {
        var (service, fake, db, _) = await ArrangeAsync("sam.partner", new() { ["Upload:MaxMegabytes"] = "1" });
        var id = await GreenleafAsync(db);

        Assert.False((await service.AttachAsync(id, "a.csv", "text/csv", [], null, null)).Succeeded);
        Assert.False((await service.AttachAsync(id, "a.csv", "text/csv", new byte[1024 * 1024 + 1], null, null)).Succeeded);
        Assert.Empty(fake.Sent);
    }

    [Fact]
    public async Task With_no_destination_and_no_database_storage_the_feature_is_off()
    {
        var (service, _, db, _) = await ArrangeAsync("sam.partner", withDestination: false);
        var id = await GreenleafAsync(db);

        Assert.False((await service.OptionsAsync()).Available);
        Assert.False((await service.AttachAsync(id, "a.csv", "text/csv", Data, null, null)).Succeeded);
        Assert.Empty(await service.AttachmentsAsync(id));
    }
}

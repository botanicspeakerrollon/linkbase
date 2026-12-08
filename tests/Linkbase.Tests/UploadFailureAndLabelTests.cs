using Bunit;
using Linkbase.Core;
using Linkbase.Core.Models;
using Linkbase.Core.Security;
using Linkbase.Core.Upload;
using Linkbase.Data;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Linkbase.Tests;

// Attaching a file when something goes wrong, and choosing a label on the panel (INT-6). The people are the consultancy
// model's made-up ones.
[Trait("Category", "Database")]
public sealed class UploadFailureAndLabelTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private static readonly byte[] Data = "a,b\n"u8.ToArray();

    private sealed class Resolver(ModelSecurity security, string user) : IViewerResolver
    {
        private readonly ViewerDirectory _directory = ViewerDirectory.Create(security);
        public async ValueTask<Viewer> ResolveAsync(ModelSecurity _, CancellationToken cancellationToken = default) =>
            await _directory.ResolveAsync(user, cancellationToken);
    }

    // Answers as told: a reference back, a refusal, or an exception on the way out or on the way back.
    private sealed class Destination(string id = "archive") : IFileDestination
    {
        public string Id => id;
        public string Name => "The " + id;
        public UploadResult Answer { get; set; } = new(true, "201", "ref-1");
        public Exception? OnSend { get; set; }
        public Exception? OnFetch { get; set; }
        public List<UploadRequest> Sent { get; } = [];

        public Task<UploadResult> SendAsync(UploadRequest request, CancellationToken cancellationToken)
        {
            Sent.Add(request);
            return OnSend is null ? Task.FromResult(Answer) : Task.FromException<UploadResult>(OnSend);
        }

        public Task<FetchedFile?> FetchAsync(string reference, int maxBytes, CancellationToken cancellationToken) =>
            OnFetch is null ? Task.FromResult<FetchedFile?>(new FetchedFile("back.csv", "text/csv", Data)) : Task.FromException<FetchedFile?>(OnFetch);
    }

    // Takes files and never gives one back: it leaves FetchAsync as the interface has it.
    private sealed class OneWay : IFileDestination
    {
        public string Id => "oneway";
        public string Name => "One way";
        public Task<UploadResult> SendAsync(UploadRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new UploadResult(true, "201", "ref-1"));
    }

    // A file that turns out to be bigger than it said when it is read.
    private sealed class GrowingFile : IBrowserFile
    {
        public string Name => "growing.bin";
        public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;
        public long Size => 3;
        public string ContentType => "application/octet-stream";
        public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken cancellationToken = default) =>
            throw new IOException("Too big.");
    }

    private sealed record Arranged(string RecordId, ModelFactory Db, ModelSecurity Security, IConfiguration Configuration)
    {
        public UploadService Service(string user, params IFileDestination[] destinations) =>
            new(destinations, Configuration, Db, new LabelRepository(Db), new Resolver(Security, user),
                new ConfiguredUserAccessor(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Security:User"] = user }).Build()),
                new CurrentModel(new ModelCatalog(Configuration, Linkbase.Domains.RegisteredDomains.Registry), Linkbase.Domains.RegisteredDomains.Registry));
    }

    private async Task<Arranged> ArrangeAsync(Dictionary<string, string?>? settings = null, string? sql = null)
    {
        var db = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(db, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        var security = (await new LabelRepository(db).SettingsAsync())!;
        await using var context = db.CreateDbContext();
        if (sql is not null)
        {
            await context.Database.ExecuteSqlRawAsync(sql);
        }

        var id = await context.Nodes.Where(n => n.Name.ToLower().Contains("greenleaf")).Select(n => n.Id).SingleAsync();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Models:consultancy:Name"] = "Example consultancy" })
            .AddInMemoryCollection(settings ?? [])
            .Build();
        return new Arranged(id, db, security, configuration);
    }

    private static Dictionary<string, string?> KeptHere => new() { ["Upload:Store:Database"] = "true" };

    private static Task<UploadOutcome> Attach(UploadService service, string record, string name = "plan.csv", string? to = null, LabelValue? label = null) =>
        service.AttachAsync(record, name, "text/csv", Data, to, label);

    [Theory]
    [InlineData("")]
    [InlineData("a\tb.csv")]
    [InlineData("long")]
    public async Task A_file_name_that_is_empty_too_long_or_holds_control_characters_is_refused(string name)
    {
        var arranged = await ArrangeAsync(KeptHere);

        var outcome = await Attach(arranged.Service("ava.lindqvist"), arranged.RecordId, name == "long" ? new string('x', 201) : name);

        Assert.Equal((false, "The file name must be 1 to 200 characters."), (outcome.Succeeded, outcome.Message));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("nowhere")]
    public async Task With_two_destinations_one_of_them_has_to_be_chosen(string? chosen)
    {
        var arranged = await ArrangeAsync();
        var (first, second) = (new Destination("first"), new Destination("second"));

        var outcome = await Attach(arranged.Service("ava.lindqvist", first, second), arranged.RecordId, to: chosen);

        Assert.Equal((false, "Choose where to send the file."), (outcome.Succeeded, outcome.Message));
        Assert.Empty(first.Sent);
        Assert.Empty(second.Sent);
    }

    [Theory]
    [InlineData(true, "The address refused it.")]
    [InlineData(false, "The destination couldn't be reached.")]
    public async Task A_destination_that_throws_is_reported_without_its_workings(bool http, string said)
    {
        var arranged = await ArrangeAsync();
        var destination = new Destination
        {
            OnSend = http ? new HttpRequestException("The address refused it.") : new InvalidOperationException("secret detail"),
        };

        var outcome = await Attach(arranged.Service("ava.lindqvist", destination), arranged.RecordId);

        Assert.Equal((false, $"plan.csv wasn't attached: {said}"), (outcome.Succeeded, outcome.Message));
    }

    [Fact]
    public async Task A_file_whose_destination_has_gone_or_fails_or_cannot_give_it_back_is_not_served()
    {
        var arranged = await ArrangeAsync();
        var destination = new Destination();
        var service = arranged.Service("ava.lindqvist", destination);
        Assert.True((await Attach(service, arranged.RecordId)).Succeeded);
        var file = Assert.Single(await service.AttachmentsAsync(arranged.RecordId));
        Assert.NotNull(await service.FetchAsync(file.Id));

        destination.OnFetch = new HttpRequestException("gone");
        Assert.Null(await service.FetchAsync(file.Id));
        Assert.Null(await arranged.Service("ava.lindqvist").FetchAsync(file.Id));

        var oneWay = arranged.Service("ava.lindqvist", new OneWay());
        Assert.True((await Attach(oneWay, arranged.RecordId, "other.csv")).Succeeded);
        var other = (await oneWay.AttachmentsAsync(arranged.RecordId)).Single(a => a.FileName == "other.csv");
        Assert.Null(await oneWay.FetchAsync(other.Id));
    }

    [Fact]
    public async Task A_model_not_yet_migrated_takes_a_file_to_a_destination_but_cannot_keep_one()
    {
        var arranged = await ArrangeAsync(sql: "DROP TABLE upload_content; DROP TABLE upload_log;");
        var destination = new Destination();
        var service = arranged.Service("ava.lindqvist", destination);

        var sent = await Attach(service, arranged.RecordId);

        Assert.True(sent.Succeeded, sent.Message);
        Assert.Single(destination.Sent);
        Assert.Empty(await service.AttachmentsAsync(arranged.RecordId));
        Assert.Null(await service.FetchAsync(1));

        arranged.Configuration["Upload:Store:Database"] = "true";
        var kept = await Attach(arranged.Service("ava.lindqvist"), arranged.RecordId);
        Assert.Equal((false, "plan.csv wasn't attached: it couldn't be stored."), (kept.Succeeded, kept.Message));
    }

    [Fact]
    public async Task A_label_using_a_part_the_model_does_not_have_is_refused()
    {
        var arranged = await ArrangeAsync(KeptHere, "UPDATE model_setting SET security = security - 'AllOf'");

        var outcome = await Attach(arranged.Service("ava.lindqvist"), arranged.RecordId, label: new LabelValue(null, [], ["Harbourline"]));

        Assert.Equal((false, "That label uses a part this model doesn't have."), (outcome.Succeeded, outcome.Message));
    }

    [Fact]
    public async Task In_a_model_with_no_security_every_attached_file_is_listed()
    {
        var arranged = await ArrangeAsync(KeptHere, "UPDATE model_setting SET security = NULL");
        var service = arranged.Service("guest");

        Assert.True((await Attach(service, arranged.RecordId, label: new LabelValue("confidential", [], []))).Succeeded);

        var file = Assert.Single(await service.AttachmentsAsync(arranged.RecordId));
        Assert.Null(file.Label);
    }

    [Fact]
    public void Registering_uploads_adds_the_http_destination_only_when_an_address_is_set()
    {
        static ServiceProvider Build(string? url, bool allowPrivate)
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Upload:Url"] = url,
                ["Extraction:AllowPrivateAddresses"] = allowPrivate ? "true" : "false",
            }).Build();
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddFileUpload(configuration);
            services.AddFileDestination<OneWay>();
            return services.BuildServiceProvider();
        }

        using var without = Build(null, false);
        using (var scope = without.CreateScope())
        {
            Assert.IsType<OneWay>(Assert.Single(scope.ServiceProvider.GetServices<IFileDestination>()));
        }

        foreach (var allowPrivate in new[] { false, true })
        {
            using var with = Build("https://files.example/upload", allowPrivate);
            using var scope = with.CreateScope();
            Assert.Equal(["http", "oneway"], scope.ServiceProvider.GetServices<IFileDestination>().Select(d => d.Id).Order());
        }
    }

    private IRenderedComponent<RecordAttachments> Panel(Arranged arranged, string user, params IFileDestination[] destinations)
    {
        Services.AddSingleton(arranged.Configuration);
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(arranged.Db);
        Services.AddSingleton<LabelRepository>();
        Services.AddSingleton<IViewerResolver>(new Resolver(arranged.Security, user));
        Services.AddSingleton(new ModelCatalog(arranged.Configuration, Linkbase.Domains.RegisteredDomains.Registry));
        Services.AddSingleton<CurrentModel>();
        foreach (var destination in destinations)
        {
            Services.AddSingleton(destination);
        }

        Services.AddSingleton<UploadService>();
        var cut = RenderPage<RecordAttachments>(p => p.Add(c => c.RecordId, arranged.RecordId));
        Press(cut, "Attach a file");
        return cut;
    }

    private static MudSelect<string> Select(IRenderedComponent<RecordAttachments> cut, string label) =>
        cut.FindComponents<MudSelect<string>>().Single(s => s.Instance.Label == label).Instance;

    [Fact]
    public async Task The_label_chosen_on_the_panel_goes_with_the_file()
    {
        var arranged = await ArrangeAsync(KeptHere);
        var destination = new Destination();
        var cut = Panel(arranged, "ava.lindqvist", destination);

        Sees(cut, "Sensitivity");
        await cut.InvokeAsync(() => Select(cut, "Sensitivity").ValueChanged.InvokeAsync("internal"));
        await cut.InvokeAsync(() => Select(cut, "Practice").SelectedValuesChanged.InvokeAsync(["Design"]));
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("a,b", "plan.csv"));
        Sees(cut, "plan.csv (3 B)");
        Press(cut, "Attach");

        Told("Attached plan.csv");
        var label = Assert.Single(destination.Sent).Label!;
        Assert.Equal("internal", label.Level);
        Assert.Equal(["Design"], label.AnyOf);
        Assert.Empty(label.AllOf);
        Sees(cut, "internal; any of Design");
    }

    [Fact]
    public async Task A_refused_send_is_said_on_the_panel_which_stays_open()
    {
        var arranged = await ArrangeAsync();
        var destination = new Destination { Answer = new UploadResult(false, "The address answered 500.") };
        var cut = Panel(arranged, "ava.lindqvist", destination);

        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("a,b", "plan.csv"));
        Sees(cut, "plan.csv (3 B)");
        Press(cut, "Attach");

        cut.WaitForAssertion(() => Assert.Contains("plan.csv wasn't attached: The address answered 500.", cut.Find(".mud-alert").TextContent));
        Assert.NotEmpty(cut.FindAll("#attach-panel"));
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_within_the_limit_is_refused_on_the_panel()
    {
        var arranged = await ArrangeAsync(KeptHere);
        var cut = Panel(arranged, "ava.lindqvist");

        await cut.InvokeAsync(() => cut.FindComponent<MudFileUpload<IBrowserFile>>().Instance.FilesChanged.InvokeAsync(new GrowingFile()));
        Sees(cut, "growing.bin (3 B)");
        Press(cut, "Attach");

        cut.WaitForAssertion(() => Assert.Contains("The file is over the 10 MB limit.", cut.Find(".mud-alert").TextContent));
    }
}

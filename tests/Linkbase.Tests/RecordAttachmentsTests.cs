using Bunit;
using Linkbase.Core;
using Linkbase.Core.Models;
using Linkbase.Core.Security;
using Linkbase.Core.Upload;
using Linkbase.Data;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Linkbase.Tests;

// A record's Attachments on its page (INT-6): what is listed, where each name links to, and attaching a file from the panel. The
// service behind it has its own tests (UploadTests); these are about the page. The consultancy model's people are made up.
[Trait("Category", "Database")]
public sealed class RecordAttachmentsTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private sealed class Factory(string connectionString) : IDbContextFactory<LinkbaseDbContext>
    {
        public LinkbaseDbContext CreateDbContext() => new(new DbContextOptionsBuilder<LinkbaseDbContext>().UseNpgsql(connectionString).Options);
    }

    // Takes what it is given, and gives a reference back only when told to.
    private sealed class Destination(bool givesReference) : IFileDestination
    {
        public string Id => "archive";
        public string Name => "The archive";
        public List<UploadRequest> Sent { get; } = [];

        public Task<UploadResult> SendAsync(UploadRequest request, CancellationToken cancellationToken)
        {
            Sent.Add(request);
            return Task.FromResult(new UploadResult(true, "201", givesReference ? "ref-" + Sent.Count : null));
        }

        public Task<FetchedFile?> FetchAsync(string reference, int maxBytes, CancellationToken cancellationToken) =>
            Task.FromResult<FetchedFile?>(null);
    }

    // The consultancy model in a database of its own, chosen as the current model under the key "consultancy", with the upload
    // settings given. Returns the id of a record to attach to.
    private async Task<(string RecordId, Factory Db)> ArrangeAsync(Dictionary<string, string?> settings, IFileDestination? destination = null)
    {
        var db = new Factory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(db, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Models:consultancy:Name"] = "Example consultancy" })
            .AddInMemoryCollection(settings)
            .Build();

        Services.AddSingleton<IConfiguration>(configuration);
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(db);
        Services.AddSingleton<LabelRepository>();
        Services.AddSingleton(new ModelCatalog(configuration, Linkbase.Domains.RegisteredDomains.Registry));
        Services.AddSingleton<CurrentModel>();
        if (destination is not null)
        {
            Services.AddSingleton(destination);
        }

        Services.AddSingleton<UploadService>();

        await using var context = db.CreateDbContext();
        var id = await context.Nodes.Where(n => n.Name.ToLower().Contains("greenleaf")).Select(n => n.Id).SingleAsync();
        return (id, db);
    }

    private IRenderedComponent<RecordAttachments> Show(string recordId) =>
        RenderPage<RecordAttachments>(p => p.Add(c => c.RecordId, recordId));

    [Fact]
    public async Task A_kept_file_is_listed_with_a_link_to_the_current_models_download()
    {
        var (record, _) = await ArrangeAsync(new() { ["Upload:Store:Database"] = "true" });
        var outcome = await Services.GetRequiredService<UploadService>().AttachAsync(record, "plan.csv", "text/csv", "a,b\n"u8.ToArray(), "", null);
        Assert.True(outcome.Succeeded, outcome.Message);
        var file = Assert.Single(await Services.GetRequiredService<UploadService>().AttachmentsAsync(record));

        var cut = Show(record);

        Sees(cut, "Attachments");
        cut.WaitForAssertion(() =>
        {
            var link = cut.Find("a[download]");
            Assert.Equal($"/uploads/consultancy/{file.Id}", link.GetAttribute("href"));
            Assert.Equal("plan.csv", link.GetAttribute("download"));
            Assert.Equal("plan.csv", link.TextContent.Trim());
        });
        Sees(cut, "4 B");
        Sees(cut, "test.user");
    }

    [Fact]
    public async Task A_file_its_destination_cant_give_back_is_listed_but_not_linked_even_where_attaching_is_off()
    {
        var (record, db) = await ArrangeAsync([]);
        await using (var context = db.CreateDbContext())
        {
            context.UploadLogs.Add(new UploadLog
            {
                FileName = "minutes.docx",
                SizeBytes = 3 * 1024 * 1024,
                SentBy = "sam.partner",
                Succeeded = true,
                NodeId = record,
                Destination = "gone",
                LabelLevel = "internal",
            });
            await context.SaveChangesAsync();
        }

        var cut = Show(record);

        Sees(cut, "minutes.docx");
        Sees(cut, "Can't be fetched");
        Sees(cut, "3 MB");
        Sees(cut, "internal");
        Assert.Empty(cut.FindAll("a[download]"));
        Assert.False(HasControl(cut, "Attach a file"));
    }

    [Fact]
    public async Task With_nothing_to_list_and_nowhere_to_keep_a_file_nothing_is_shown()
    {
        var (record, _) = await ArrangeAsync([]);

        var cut = Show(record);

        cut.WaitForAssertion(() => Assert.Equal("", cut.Markup.Trim()));
    }

    [Fact]
    public async Task A_file_attached_from_the_panel_is_kept_and_listed()
    {
        var (record, _) = await ArrangeAsync(new() { ["Upload:Store:Database"] = "true" });
        var cut = Show(record);

        Press(cut, "Attach a file");
        Sees(cut, "The file is kept here and listed on this record.");
        Sees(cut, "The label says who may see it.");
        Assert.True(cut.Find("button.mud-button-filled").HasAttribute("disabled"), "Attach is pressed with no file chosen");

        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("hello", "notes.txt"));
        Sees(cut, "notes.txt (5 B)");
        Press(cut, "Attach");

        Told("Attached notes.txt");
        cut.WaitForAssertion(() => Assert.Equal("notes.txt", cut.Find("a[download]").TextContent.Trim()));
        Assert.True(HasControl(cut, "Attach a file"), "The panel closes once the file is attached");
    }

    [Fact]
    public async Task Ctrl_enter_attaches_and_escape_closes_the_panel()
    {
        var (record, _) = await ArrangeAsync(new() { ["Upload:Store:Database"] = "true" });
        var cut = Show(record);

        Press(cut, "Attach a file");
        cut.Find("#attach-panel").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("#attach-panel")));

        Press(cut, "Attach a file");
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("a,b", "plan.csv"));
        Sees(cut, "plan.csv (3 B)");
        cut.Find("#attach-panel").KeyDown(new KeyboardEventArgs { Key = "Enter", CtrlKey = true });

        Told("Attached plan.csv");
        cut.WaitForAssertion(() => Assert.Equal("plan.csv", cut.Find("a[download]").TextContent.Trim()));
    }

    [Fact]
    public async Task Cancel_closes_the_panel_and_forgets_the_chosen_file()
    {
        var (record, _) = await ArrangeAsync(new() { ["Upload:Store:Database"] = "true" });
        var cut = Show(record);

        Press(cut, "Attach a file");
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("a,b", "plan.csv"));
        Sees(cut, "plan.csv (3 B)");
        Press(cut, "Cancel");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("#attach-panel")));

        Press(cut, "Attach a file");
        DoesNotSee(cut, "plan.csv");
    }

    [Fact]
    public async Task A_file_over_the_limit_is_refused_with_the_limit()
    {
        var (record, _) = await ArrangeAsync(new() { ["Upload:Store:Database"] = "true", ["Upload:MaxMegabytes"] = "1" });
        var cut = Show(record);

        Press(cut, "Attach a file");
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromBinary(new byte[(1024 * 1024) + 1], "big.bin"));

        // The picker turns it away before the panel sees it, so there is nothing to attach.
        cut.WaitForAssertion(() => Assert.Contains("File 'big.bin' exceeds the maximum allowed size of 1048576 bytes.", cut.Find("#attach-panel").TextContent));
        DoesNotSee(cut, "big.bin (");
        Assert.True(cut.Find("button.mud-button-filled").HasAttribute("disabled"), "Attach is pressed with no file chosen");
        Assert.Empty(cut.FindAll("a[download]"));
    }

    [Fact]
    public async Task With_a_destination_as_well_the_person_chooses_where_it_goes()
    {
        var destination = new Destination(givesReference: true);
        var (record, _) = await ArrangeAsync(new() { ["Upload:Store:Database"] = "true" }, destination);
        var cut = Show(record);

        Press(cut, "Attach a file");

        Sees(cut, "The file is kept here and can also be sent to The archive, and is listed on this record.");
        Field(cut, "Send to");
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("hello", "notes.txt"));
        Sees(cut, "notes.txt (5 B)");
        Press(cut, "Attach");

        Told("kept here and sent to The archive");
        var sent = Assert.Single(destination.Sent);
        Assert.Equal(("notes.txt", "consultancy", "test.user"), (sent.FileName, sent.Model, sent.SentBy));
    }

    [Fact]
    public async Task With_only_a_destination_the_file_is_handed_on_and_listed()
    {
        var destination = new Destination(givesReference: false);
        var (record, _) = await ArrangeAsync([], destination);
        var cut = Show(record);

        Press(cut, "Attach a file");

        Sees(cut, "The file is handed to The archive and listed here.");
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("hello", "notes.txt"));
        Sees(cut, "notes.txt (5 B)");
        Press(cut, "Attach");

        Told("sent to The archive");
        Sees(cut, "Can't be fetched");
    }
}

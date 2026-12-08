using Linkbase.Core;
using Linkbase.Core.CsvImport;
using Linkbase.Core.Security;
using Linkbase.Core.Staging;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;

namespace Linkbase.Tests;

// One label for everything an import adds.
[Trait("Category", "Database")]
public sealed class ImportLabelTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>, IDisposable
{
    private readonly List<string> _files = [];

    private async Task<ModelFactory> ConsultancyAsync()
    {
        var factory = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        return factory;
    }

    private CsvFile Csv(string text)
    {
        var path = Path.Combine(Path.GetTempPath(), $"linkbase-label-{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, text);
        _files.Add(path);
        return CsvImportService.Read(path, "suppliers.csv");
    }

    private static readonly CsvRecordMapping Suppliers = new("Supplier", 0, 1, []);

    private static async Task<string> LabelAsync(ModelFactory factory, string id)
    {
        await using var db = factory.CreateDbContext();
        var n = await db.Nodes.AsNoTracking().Where(x => x.Id == id).Select(x => new { x.LabelLevel, x.LabelAny, x.LabelAll }).SingleAsync();
        return $"{n.LabelLevel} | {string.Join(",", n.LabelAny)} | {string.Join(",", n.LabelAll)}";
    }

    [Fact]
    public async Task Every_record_and_link_an_import_adds_takes_the_label()
    {
        var factory = await ConsultancyAsync();
        var import = new CsvImportService(factory);
        var label = new LabelValue("confidential", ["Design"], ["Greenleaf"]);
        string person;
        await using (var db = factory.CreateDbContext())
        {
            person = await db.Nodes.Where(n => n.Type == "Person").OrderBy(n => n.Id).Select(n => n.Key).FirstAsync();
        }

        await import.ImportAsync(Csv("id,name\ns1,Acme\ns2,Brill\n"), Suppliers, label);
        await import.ImportAsync(Csv($"person,supplier\n{person},s1\n"), new CsvLinkMapping("Person", 0, "BUYS_FROM", "Supplier", 1, []), label);

        Assert.Equal("2 | Design | Greenleaf", await LabelAsync(factory, "supplier:s1"));
        Assert.Equal("2 | Design | Greenleaf", await LabelAsync(factory, "supplier:s2"));
        await using var read = factory.CreateDbContext();
        var link = await read.NodeLinks.AsNoTracking().SingleAsync(l => l.RelType == "BUYS_FROM");
        Assert.Equal((2, "Design", "Greenleaf"), (link.LabelLevel, Assert.Single(link.LabelAny), Assert.Single(link.LabelAll)));
    }

    [Fact]
    public async Task A_part_left_empty_takes_the_default_and_records_already_there_keep_their_label()
    {
        var factory = await ConsultancyAsync();
        var writes = factory.With(TestLabels.Configured(("Fallback:Level", "internal"), ("Fallback:AllOf:0", "Northgate")));
        await new CsvImportService(factory).ImportAsync(Csv("id,name\ns1,Acme\n"), Suppliers);

        await new CsvImportService(writes).ImportAsync(
            Csv("id,name\ns1,Acme Ltd\ns2,Brill\n"), Suppliers with { UpdateExisting = true }, new LabelValue(null, [], ["Greenleaf"]));

        Assert.Equal("0 | * | ", await LabelAsync(factory, "supplier:s1"));
        Assert.Equal("1 | * | Greenleaf", await LabelAsync(factory, "supplier:s2"));
    }

    [Fact]
    public async Task The_label_stays_with_a_staged_import_until_it_is_committed_and_can_be_taken_off()
    {
        var factory = await ConsultancyAsync();
        var staging = new ImportStagingService(factory);
        var kept = await new CsvImportService(factory).StageAsync(Csv("id,name\ns1,Acme\n"), Suppliers);
        var cleared = await new CsvImportService(factory).StageAsync(Csv("id,name\ns2,Brill\n"), Suppliers);

        await staging.SetLabelAsync(kept, new LabelValue("confidential", [], []));
        await staging.SetLabelAsync(cleared, new LabelValue("confidential", [], []));
        await staging.SetLabelAsync(cleared, null);

        Assert.Equal("confidential", (await staging.GetAsync(kept))!.Label!.Level);
        Assert.Null((await staging.GetAsync(cleared))!.Label);
        await staging.CommitAsync(kept);
        await staging.CommitAsync(cleared);
        Assert.Equal("2 | * | ", await LabelAsync(factory, "supplier:s1"));
        Assert.Equal("0 | * | ", await LabelAsync(factory, "supplier:s2"));
        await Assert.ThrowsAsync<LinkbaseValidationException>(() => staging.SetLabelAsync(kept, null));
    }

    [Theory]
    [InlineData("secret", null, "'secret'")]
    [InlineData(null, "Legal", "'Legal'")]
    public async Task A_value_the_model_does_not_have_is_refused(string? level, string? anyOf, string expected)
    {
        var factory = await ConsultancyAsync();
        var batch = await new CsvImportService(factory).StageAsync(Csv("id,name\ns1,Acme\n"), Suppliers);

        var ex = await Assert.ThrowsAsync<LinkbaseValidationException>(
            () => new ImportStagingService(factory).SetLabelAsync(batch, new LabelValue(level, anyOf is null ? [] : [anyOf], [])));

        Assert.Contains(expected, ex.Message);
        Assert.Null((await new ImportStagingService(factory).GetAsync(batch))!.Label);
    }

    [Fact]
    public async Task A_label_the_importer_does_not_hold_writes_nothing()
    {
        var factory = await ConsultancyAsync();
        var batch = await new CsvImportService(factory).StageAsync(Csv("id,name\ns1,Acme\n"), Suppliers);
        var staging = new ImportStagingService(await GuestAsync(factory));
        await staging.SetLabelAsync(batch, new LabelValue("confidential", [], []));

        var ex = await Assert.ThrowsAsync<LinkbaseValidationException>(() => staging.CommitAsync(batch));

        Assert.StartsWith("Nothing was written.", ex.Message);
        await using var read = factory.CreateDbContext();
        Assert.False(await read.Nodes.AnyAsync(n => n.Type == "Supplier"));
        Assert.NotNull((await staging.GetAsync(batch))!.Label);
    }

    // The factory a guest's requests use, with row security on.
    private static async Task<ModelFactory> GuestAsync(ModelFactory factory)
    {
        var security = (await new LabelRepository(factory).SettingsAsync())!;
        string connectionString;
        await using (var owner = factory.CreateDbContext())
        {
            connectionString = owner.Database.GetConnectionString()!;
            await RowSecurity.EnableAsync(owner);
        }

        var guest = await ViewerDirectory.Create(security).ResolveAsync("guest");
        return new ModelFactory(connectionString, new ViewerConnectionInterceptor(new RowSecurityState(TimeProvider.System), new Fixed(guest)));
    }

    // Imports read and write through their own SQL, so each of these checks that it still runs as the viewer.
    [Fact]
    public async Task An_import_cannot_change_a_record_its_importer_cannot_see()
    {
        var factory = await ConsultancyAsync();
        await new CsvImportService(factory).ImportAsync(Csv("id,name\ns1,Acme\n"), Suppliers, new LabelValue("confidential", [], []));
        var viewing = await GuestAsync(factory);

        await new CsvImportService(viewing).ImportAsync(Csv("id,name\ns1,Overwritten\ns2,Brill\n"), Suppliers with { UpdateExisting = true });

        await using var read = factory.CreateDbContext();
        Assert.Equal(["Acme", "Brill"], await read.Nodes.Where(n => n.Type == "Supplier").OrderBy(n => n.Id).Select(n => n.Name).ToListAsync());
    }

    [Fact]
    public async Task The_check_for_links_already_there_does_not_count_ones_the_importer_cannot_see()
    {
        var factory = await ConsultancyAsync();
        var import = new CsvImportService(factory);
        await import.ImportAsync(Csv("id,name\ns1,Acme\n"), Suppliers);
        var viewing = await GuestAsync(factory);
        string person;
        await using (var db = viewing.CreateDbContext())
        {
            await db.Database.OpenConnectionAsync();
            person = await db.Nodes.Where(n => n.Type == "Person").OrderBy(n => n.Id).Select(n => n.Key).FirstAsync();
        }

        var mapping = new CsvLinkMapping("Person", 0, "BUYS_FROM", "Supplier", 1, []);
        var file = Csv($"person,supplier\n{person},s1\n");
        await import.ImportAsync(file, mapping, new LabelValue("confidential", [], []));

        Assert.Equal(1, (await import.PlanAsync(file, mapping)).AlreadyThere);
        Assert.Equal(0, (await new CsvImportService(viewing).PlanAsync(file, mapping)).AlreadyThere);
    }

    private sealed class Fixed(Viewer viewer) : IViewerResolver
    {
        public ValueTask<Viewer> ResolveAsync(ModelSecurity security, CancellationToken cancellationToken = default) => ValueTask.FromResult(viewer);
    }

    public void Dispose()
    {
        foreach (var file in _files)
        {
            File.Delete(file);
        }
    }
}

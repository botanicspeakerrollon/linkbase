using Linkbase.Core;
using Linkbase.Core.CsvImport;
using Linkbase.Core.Models;
using Linkbase.Core.Security;
using Linkbase.Core.Staging;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Linkbase.Tests;

// Who may label and import is decided by a claim (Auth:Admin) and refused where the work is done, not only hidden in the menus.
[Trait("Category", "Database")]
public sealed class AdminAccessTests(PostgresFixture fixture) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly List<string> _files = [];

    private static AdminAccess Access(string? group) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Admin:Claim"] = "groups",
            ["Auth:Admin:Values"] = "owners",
        }).Build(), new FixedUser(new CurrentUser("sam", group is null ? [] : [KeyValuePair.Create("groups", group)])));

    private sealed class FixedUser(CurrentUser user) : ICurrentUserAccessor
    {
        public ValueTask<CurrentUser> GetAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(user);
    }

    private async Task<ModelFactory> ConsultancyAsync()
    {
        var factory = new ModelFactory(await fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        return factory;
    }

    private CsvFile Csv(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"linkbase-admin-test-{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, content);
        _files.Add(path);
        return CsvImportService.Read(path, "suppliers.csv");
    }

    private static readonly CsvRecordMapping Suppliers = new("Supplier", 0, 1, []);

    [Fact]
    public async Task A_user_who_is_not_an_administrator_cannot_change_labels()
    {
        var factory = await ConsultancyAsync();

        var refused = await Assert.ThrowsAsync<LinkbaseValidationException>(() =>
            new LabelRepository(factory, Access("staff")).EditNodesAsync(["project:pr2"], new LabelEdit(Level: "confidential"), null));

        Assert.Equal(AdminAccess.RefusedMessage, refused.Message);
        Assert.Equal(1, await new LabelRepository(factory, Access("owners")).EditNodesAsync(["project:pr2"], new LabelEdit(Level: "confidential"), null));
    }

    [Fact]
    public async Task A_user_who_is_not_an_administrator_cannot_stage_commit_or_undo_an_import()
    {
        var factory = await ConsultancyAsync();
        var file = Csv("id,name\ns1,Acme\n");
        var admin = Access("owners");
        var batch = await new CsvImportService(factory, null, admin).StageAsync(file, Suppliers);

        var other = Access("staff");
        await Assert.ThrowsAsync<LinkbaseValidationException>(() => new CsvImportService(factory, null, other).StageAsync(file, Suppliers));
        await Assert.ThrowsAsync<LinkbaseValidationException>(() => new ImportStagingService(factory, null, other).CommitAsync(batch));
        await Assert.ThrowsAsync<LinkbaseValidationException>(() => new ImportStagingService(factory, null, other).DiscardAsync(batch));
        await Assert.ThrowsAsync<LinkbaseValidationException>(() => new ImportStagingService(factory, null, other).UndoAsync(batch));

        // Reading is not refused, and an administrator can carry on with what was staged.
        Assert.NotNull(await new ImportStagingService(factory, null, other).GetAsync(batch));
        Assert.Equal(1, (await new ImportStagingService(factory, null, admin).CommitAsync(batch)).Records);
    }

    [Fact]
    public async Task An_import_records_who_staged_it_and_who_committed_it()
    {
        var factory = await ConsultancyAsync();
        var admin = Access("owners");
        var user = new FixedUser(new CurrentUser("sam", []));
        var batch = await new CsvImportService(factory, null, admin, user).StageAsync(Csv("id,name\ns1,Acme\n"), Suppliers);
        await new ImportStagingService(factory, null, admin, user).CommitAsync(batch);

        await using var db = factory.CreateDbContext();
        Assert.Equal("sam", (await db.ImportBatches.SingleAsync(b => b.Id == batch)).CreatedBy);
        Assert.Equal("sam", (await db.Justifications.SingleAsync(j => j.ImportBatchId == batch)).Actor);
    }

    [Fact]
    public async Task Without_an_admin_claim_set_nothing_is_refused()
    {
        var factory = await ConsultancyAsync();
        var everyone = new AdminAccess(new ConfigurationBuilder().Build(), new FixedUser(new CurrentUser("sam")));

        Assert.Equal(1, await new LabelRepository(factory, everyone).EditNodesAsync(["project:pr2"], new LabelEdit(Level: "confidential"), null));
    }

    public void Dispose()
    {
        foreach (var file in _files)
        {
            File.Delete(file);
        }
    }
}

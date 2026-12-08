using Bunit;
using Linkbase.Core;
using Linkbase.Core.Explore;
using Linkbase.Core.Graph;
using Linkbase.Core.History;
using Linkbase.Core.Records;
using Linkbase.Core.Security;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Linkbase.Tests;

// Two small parts of larger pages: one link's history, and the label chosen for everything an import adds.
[Trait("Category", "Database")]
public sealed class LinkHistoryAndLabelFieldTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>
{
    private async Task<ModelFactory> ConsultancyAsync()
    {
        var factory = new ModelFactory(await Fixture.CreateModelDatabaseAsync("SELECT 1"));
        await TestModels.LoadAsync(factory, RepoPaths.Resolve("models/consultancy/model.json"), TextWriter.Null);
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(factory);
        Services.AddSingleton<RecordRepository>();
        Services.AddSingleton<HistoryRepository>();
        Services.AddSingleton<LabelRepository>();
        return factory;
    }

    [Fact]
    public async Task A_links_history_says_when_it_was_made_changed_and_removed_and_why()
    {
        var factory = await ConsultancyAsync();
        var records = Services.GetRequiredService<RecordRepository>();
        var person = $"person:{await records.CreateAsync("Person", null, TestModels.Person("Invented Joiner"))}";
        string project;
        await using (var db = factory.CreateDbContext())
        {
            project = await db.Nodes.Where(n => n.Type == "Project").OrderBy(n => n.Id).Select(n => n.Id).FirstAsync();
        }

        await records.AddLinkAsync(person, "WORKS_ON", project, new Dictionary<string, string?> { ["role"] = "Made-up role" }, new ChangeReason("Joined the work"));
        long link;
        await using (var db = factory.CreateDbContext())
        {
            link = await db.NodeLinks.Where(l => l.SourceId == person && l.RelType == "WORKS_ON").Select(l => l.Id).SingleAsync();
        }

        await records.UpdateLinkAsync(link, new Dictionary<string, string?> { ["role"] = null, ["days_a_week"] = "2" }, new ChangeReason("Changed what they do"));
        await records.RemoveLinkAsync(link, new ChangeReason("Left the work"));
        var edge = new GraphEdge(person, project, "WORKS_ON");

        var cut = RenderPage<LinkHistory>(p => p.Add(x => x.Edge, edge));

        Sees(cut, "Linked.");
        Sees(cut, "Unlinked.");
        Sees(cut, "Role: Made-up role → (empty)");
        Sees(cut, "Days a week: (empty) → 2");
        Sees(cut, "Changed what they do");

        // Being given the same link again reads nothing more.
        cut.Render(p => p.Add(x => x.Edge, edge));
        Sees(cut, "Linked.");
    }

    [Fact]
    public async Task The_label_for_what_is_added_is_built_from_each_part_and_read_back_in_words()
    {
        await ConsultancyAsync();
        LabelValue? chosen = null;
        var cut = RenderPage<LabelFields>(p => p.Add(x => x.ValueChanged, value => chosen = value));
        Sees(cut, "Label what is added");
        Assert.Null(cut.Instance.Describe(null));

        var level = cut.FindComponents<MudSelect<string>>().First(s => s.Instance.Label == "Sensitivity").Instance;
        await cut.InvokeAsync(() => level.ValueChanged.InvokeAsync("internal"));
        var practice = cut.FindComponents<MudSelect<string>>().First(s => s.Instance.Label == "Practice").Instance;
        await cut.InvokeAsync(() => practice.SelectedValuesChanged.InvokeAsync(["Design", "Delivery"]));
        var agreement = cut.FindComponents<MudSelect<string>>().First(s => s.Instance.Label == "NDA").Instance;
        await cut.InvokeAsync(() => agreement.SelectedValuesChanged.InvokeAsync(["Greenleaf"]));

        Assert.NotNull(chosen);
        Assert.Equal("Sensitivity: internal; Practice: Design, Delivery; NDA: Greenleaf", cut.Instance.Describe(chosen));

        // Taking everything away again leaves no label at all.
        await cut.InvokeAsync(() => agreement.SelectedValuesChanged.InvokeAsync([]));
        await cut.InvokeAsync(() => practice.SelectedValuesChanged.InvokeAsync([]));
        await cut.InvokeAsync(() => level.ValueChanged.InvokeAsync(null));
        Assert.Null(chosen);
        Assert.Null(cut.Instance.Describe(new LabelValue(null, [], [])));
    }

    [Fact]
    public async Task A_part_with_no_fixed_values_is_typed_with_commas()
    {
        var factory = await ConsultancyAsync();
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE model_setting SET security = security::jsonb #- ARRAY['AllOf','Values']");
        }

        LabelValue? chosen = null;
        var cut = RenderPage<LabelFields>(p => p.Add(x => x.ValueChanged, value => chosen = value));
        Sees(cut, "Separate values with commas.");

        var typed = cut.FindComponent<MudTextField<string>>().Instance;
        await cut.InvokeAsync(() => typed.ValueChanged.InvokeAsync(" Made-up agreement ,, Another "));

        Assert.Equal(["Made-up agreement", "Another"], chosen!.AllOf);
    }
}

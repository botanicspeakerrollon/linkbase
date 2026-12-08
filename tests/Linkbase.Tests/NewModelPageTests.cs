using Bunit;
using Linkbase.Core.CsvImport;
using Linkbase.Core.Models;
using Linkbase.Data;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;
using Npgsql;

namespace Linkbase.Tests;

// The /new-model page: choose CSV files, correct the guesses, check, create. The model it makes is a database of its own,
// dropped again when the test ends.
[Trait("Category", "Database")]
public sealed class NewModelPageTests(PostgresFixture fixture) : UiTestBase(fixture), IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private readonly List<string> _made = [];

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;

    async Task IAsyncLifetime.DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(Fixture.ConnectionString) { Database = "postgres", Pooling = false }.ConnectionString);
        await admin.OpenAsync();
        foreach (var database in _made)
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }

        await base.DisposeAsync();
    }

    private sealed class Factory(ModelCatalog catalog, CurrentModel current) : IDbContextFactory<LinkbaseDbContext>
    {
        public LinkbaseDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<LinkbaseDbContext>().UseNpgsql(catalog.ConnectionString(current.Info)).Options);
    }

    private async Task<IRenderedComponent<NewModelPage>> OpenAsync()
    {
        var existing = await Fixture.CreateModelDatabaseAsync("SELECT 1");
        var catalog = new ModelCatalog(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Models:real:Name"] = "Real model",
            ["Models:real:ConnectionString"] = "Real",
            ["ConnectionStrings:Real"] = existing,
        }).Build(), Linkbase.Domains.RegisteredDomains.Registry);
        var current = new CurrentModel(catalog, Linkbase.Domains.RegisteredDomains.Registry);
        Services.AddSingleton(catalog);
        Services.AddSingleton(current);
        Services.AddSingleton<IDbContextFactory<LinkbaseDbContext>>(new Factory(catalog, current));
        Services.AddSingleton<CsvImportService>();
        Services.AddSingleton<CsvModelStarter>();
        Services.AddSingleton(new ModelCreator(catalog, NullLogger<ModelCreator>.Instance));
        return RenderPage<NewModelPage>();
    }

    private string Name(string stem)
    {
        var name = $"{stem} {Guid.NewGuid().ToString("N")[..8]}";
        _made.Add(ModelCreator.DatabaseFor(ModelCreator.KeyFor(name)));
        return name;
    }

    private static void Upload(IRenderedComponent<NewModelPage> cut, params (string Name, string Content)[] files) =>
        cut.FindComponent<InputFile>().UploadFiles(files.Select(f => InputFileContent.CreateFromText(f.Content, f.Name)).ToArray());

    private static (string, string) Clients => ("clients.csv", "id,name,founded\nc1,Acme,2001\nc2,Brill,1999\n");

    private static (string, string) Projects => ("projects.csv", "id,title,client_id\np1,Portal,c1\np2,Site,c2\n");

    [Fact]
    public async Task Someone_who_is_not_an_administrator_is_told_so_and_shown_no_form()
    {
        NotAnAdministrator();
        var cut = await OpenAsync();

        Sees(cut, Linkbase.Core.Security.AdminAccess.RefusedMessage);
        DoesNotSee(cut, "Name the model");
        Assert.Empty(cut.FindAll("input[type=file]"));
    }

    [Fact]
    public async Task Proposes_types_checks_and_makes_the_model()
    {
        var cut = await OpenAsync();
        Upload(cut, Clients, Projects);

        Sees(cut, "clients.csv (2 rows)");
        Sees(cut, "Check what they become");
        Sees(cut, "Links to other types");
        Assert.True(cut.FindAll("button").First(b => b.TextContent.Trim() == "Create the model").HasAttribute("disabled"));

        Press(cut, "Check");
        Sees(cut, "Nothing wrong found");

        var name = Name("Supplier risk");
        Type(cut, "Model name", name);
        DoesNotSee(cut, "Nothing wrong found");
        Press(cut, "Check");
        Sees(cut, "Nothing wrong found");
        Press(cut, "Create the model");

        Sees(cut, "Made");
        Sees(cut, name);
        Sees(cut, "Open " + name);
        DoesNotSee(cut, "Check what they become");
    }

    [Fact]
    public async Task Changing_a_field_asks_for_the_check_again()
    {
        var cut = await OpenAsync();
        Upload(cut, Clients, Projects, ("assignments.csv", "client,project\nc1,p1\nc2,p2\n"));
        Sees(cut, "assignments.csv");

        // Dropping a field asks for the check again.
        Press(cut, "Check");
        Sees(cut, "Nothing wrong found");
        cut.FindAll("input[type=checkbox]").First().Change(false);
        DoesNotSee(cut, "Nothing wrong found");

        Press(cut, "Check");
        Sees(cut, "Nothing wrong found");
    }

    [Fact]
    public async Task Says_why_a_name_that_is_taken_cannot_be_used_and_leaves_nothing_behind()
    {
        var cut = await OpenAsync();
        Upload(cut, Clients);
        Type(cut, "Model name", "real MODEL");
        Press(cut, "Check");
        Sees(cut, "Nothing wrong found");

        Press(cut, "Create the model");

        Told("already a model");
        DoesNotSee(cut, "Made ");
    }

    [Fact]
    public async Task An_empty_file_proposes_nothing()
    {
        var cut = await OpenAsync();

        Upload(cut, ("empty.csv", ""));

        DoesNotSee(cut, "Check what they become");
    }

    private static Task ChooseAsync<T>(IRenderedComponent<NewModelPage> cut, Microsoft.AspNetCore.Components.EventCallback<T> changed, T value) =>
        cut.InvokeAsync(() => changed.InvokeAsync(value));

    private static MudSelect<T> Choice<T>(IRenderedComponent<NewModelPage> cut, string label, int index = 0) =>
        cut.FindComponents<MudSelect<T>>().Where(s => s.Instance.Label == label).ElementAt(index).Instance;

    private static MudTextField<string> Box(IRenderedComponent<NewModelPage> cut, string label, int index = 0) =>
        cut.FindComponents<MudTextField<string>>().Where(s => s.Instance.Label == label).ElementAt(index).Instance;

    [Fact]
    public async Task Every_guess_can_be_corrected_and_a_bad_one_is_listed_as_a_problem()
    {
        var cut = await OpenAsync();
        Upload(cut, Clients, Projects);
        Sees(cut, "Links to other types");

        // The key, the name, a field's key and type, and the link to the other type.
        await ChooseAsync(cut, Choice<int>(cut, "Key column").ValueChanged, 0);
        await ChooseAsync(cut, Choice<int>(cut, "Name column").ValueChanged, -1);
        var field = cut.FindComponents<MudTextField<string>>().First(f => f.Instance.UserAttributes.ContainsKey("aria-label")).Instance;
        await ChooseAsync(cut, field.ValueChanged, "founded_year");
        await ChooseAsync(cut, cut.FindComponents<MudSelect<Linkbase.Data.FieldType>>().First().Instance.ValueChanged, Linkbase.Data.FieldType.Text);
        await ChooseAsync(cut, Choice<string>(cut, "To type").ValueChanged, "Client");
        await ChooseAsync(cut, Box(cut, "Relationship").ValueChanged, " bought by ");
        cut.WaitForAssertion(() => Assert.Contains("BOUGHT_BY", cut.Markup, StringComparison.Ordinal));
        Press(cut, "Check");
        Sees(cut, "Nothing wrong found");

        await ChooseAsync(cut, Box(cut, "Type").ValueChanged, "not a type name");
        Press(cut, "Check");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".mud-alert")));
        DoesNotSee(cut, "Nothing wrong found");
        Assert.True(cut.FindAll("button").First(x => x.TextContent.Trim() == "Create the model").HasAttribute("disabled"));
    }

    [Fact]
    public async Task A_file_can_be_turned_into_links_and_its_ends_chosen()
    {
        var cut = await OpenAsync();
        Upload(cut, Clients, Projects, ("assignments.csv", "client,project\nc1,p1\nc2,p2\n"));
        Sees(cut, "assignments.csv");

        await ChooseAsync(cut, Choice<string>(cut, "From type").ValueChanged, "Client");
        await ChooseAsync(cut, Choice<string>(cut, "To type", 1).ValueChanged, "Project");
        await ChooseAsync(cut, Choice<int>(cut, "Its key column").ValueChanged, 0);
        await ChooseAsync(cut, Choice<int>(cut, "Its key column", 1).ValueChanged, 1);
        await ChooseAsync(cut, Box(cut, "Relationship", 1).ValueChanged, "commissions");
        Press(cut, "Check");
        Sees(cut, "Nothing wrong found");

        // And back to records, then to links again.
        var kind = cut.FindComponents<MudRadioGroup<bool>>()[2].Instance;
        await ChooseAsync(cut, kind.ValueChanged, false);
        DoesNotSee(cut, "Nothing wrong found");
        kind = cut.FindComponents<MudRadioGroup<bool>>()[2].Instance;
        await ChooseAsync(cut, kind.ValueChanged, true);
        Press(cut, "Check");
        Sees(cut, "Nothing wrong found");
    }
}

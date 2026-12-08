using Linkbase.Core.Hooks;
using Linkbase.Core.Models;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;

namespace Linkbase.Core.Refresh;

//   dotnet run --project src/Linkbase -- refresh status [model]                      Each refreshed field: counts, due, warnings
//   dotnet run --project src/Linkbase -- refresh run <model> <field>                 Ask every record of the field now, ignoring its window
//   dotnet run --project src/Linkbase -- refresh test <model> <field> <record key>   Ask for one record now and show what came back
public sealed class RefreshCommands(IServiceProvider services, TextWriter output)
{
    public static bool IsCommand(string[] args) =>
        args is ["refresh", "status"] or ["refresh", "status", _] or ["refresh", "run", _, _] or ["refresh", "test", _, _, _];

    public async Task<int> RunAsync(string[] args)
    {
        var catalog = services.GetRequiredService<ModelCatalog>();
        var repository = services.GetRequiredService<RefreshRepository>();
        var runner = services.GetRequiredService<RefreshCoordinator>().Runner;
        var time = services.GetRequiredService<TimeProvider>();
        try
        {
            if (args is ["refresh", "status", ..])
            {
                var models = args.Length > 2 ? [Find(catalog, args[2])] : catalog.Models.ToList();
                foreach (var model in models)
                {
                    await using var db = ModelContexts.Open(catalog)(model.Key);
                    var definitions = await repository.DefinitionsAsync(db);
                    await output.WriteLineAsync($"{model.Name}: {(definitions.Count == 0 ? "no refreshed fields" : "")}".TrimEnd());
                    foreach (var d in definitions)
                    {
                        await output.WriteLineAsync($"  {d.Type}.{d.Field} every {d.Every}{(d.Window is null ? "" : $" in {d.Window}")} from {d.Source}: " +
                            $"{d.Records} records, {d.Ok} ok, {d.Skipped} skipped, {d.Failed} failed, {d.Blocked} blocked, {d.Pending} not yet asked, {d.Due} due now");
                        foreach (var warning in d.Warnings)
                        {
                            await output.WriteLineAsync($"    warning: {warning}");
                        }
                    }
                }

                return 0;
            }

            var target = Find(catalog, args[2]);
            var field = args[3];
            string? only = null;
            if (args[1] == "test")
            {
                await using var db = ModelContexts.Open(catalog)(target.Key);
                var key = args[4];
                only = await db.Nodes.AsNoTracking().Where(n => n.Key == key).Select(n => n.Id).FirstOrDefaultAsync()
                    ?? throw new LinkbaseValidationException($"{target.Name} has no record with key '{key}'.");
            }

            var asked = await runner.RunModelAsync(target.Key, field, true, args[1] == "test" ? 1 : int.MaxValue, CancellationToken.None, only);
            await output.WriteLineAsync($"Asked {asked} {(asked == 1 ? "record" : "records")} for {field} on {target.Name}.");
            if (only is not null)
            {
                await using var db = ModelContexts.Open(catalog)(target.Key);
                var state = await db.RefreshStates.AsNoTracking().Where(s => s.NodeId == only && s.FieldKey == field).FirstOrDefaultAsync();
                await output.WriteLineAsync(state is null
                    ? "That record isn't one the field refreshes (it may not match the definition's select)."
                    : $"{state.Status}{(state.Detail is null ? "" : $": {state.Detail}")}; next due {state.NextDueAt.ToUniversalTime():u} (now {time.GetUtcNow():u}).");
            }

            return 0;
        }
        catch (LinkbaseValidationException e)
        {
            await output.WriteLineAsync(e.Message);
            return 1;
        }
    }

    private static ModelInfo Find(ModelCatalog catalog, string key) =>
        catalog.Find(key) ?? throw new LinkbaseValidationException($"There's no model '{key}'. Run: model list");
}

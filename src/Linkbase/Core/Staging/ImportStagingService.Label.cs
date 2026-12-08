using System.Text.Json;
using System.Text.Json.Nodes;
using Linkbase.Core.Security;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;
using NpgsqlTypes;
using Npgsql;

namespace Linkbase.Core.Staging;

// One label for everything an import adds. It is kept on the staged batch, so that it is still there however the batch comes
// to be committed.
public sealed partial class ImportStagingService
{
    private const string LabelRefusedMessage = "Nothing was written. What this import adds would take a label you don't hold, so you couldn't see it. Choose only values you hold; if you did, one of this installation's default labels asks for more.";

    // Sets or clears (null, or a label with nothing in it) the label of a batch that is still staged.
    public async Task SetLabelAsync(long batchId, LabelValue? label, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(cancellationToken);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await EnsureStagedAsync(db, batchId, cancellationToken);
        var chosen = Chosen(label);
        if (chosen is not null)
        {
            await ModelDefaultLabels.CheckChosenAsync(db, chosen, cancellationToken);
        }

        var json = chosen is null ? null : JsonSerializer.Serialize(label, Json);
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE import_batch SET raw_payload = CASE WHEN @label IS NULL THEN raw_payload - 'label' ELSE raw_payload || jsonb_build_object('label', @label::jsonb) END, updated_at = now() WHERE id = @batch AND status = 'staged'",
            [new NpgsqlParameter("label", NpgsqlDbType.Text) { Value = (object?)json ?? DBNull.Value }, new NpgsqlParameter("batch", NpgsqlDbType.Bigint) { Value = batchId }],
            cancellationToken);
    }

    private static LabelValue? LabelIn(JsonObject summary) => summary["label"]?.Deserialize<LabelValue>(Json);

    private async Task<LabelValue?> LabelOfAsync(long batchId, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var payload = await db.ImportBatches.AsNoTracking().Where(b => b.Id == batchId).Select(b => b.RawPayload).SingleOrDefaultAsync(cancellationToken);
        return JsonNode.Parse(payload ?? "{}") is JsonObject summary ? LabelIn(summary) : null;
    }

    // The label as the writing of rows understands it, with a part left empty meaning the default's.
    private static ModelLabel? Chosen(LabelValue? label)
    {
        if (label is null)
        {
            return null;
        }

        var level = string.IsNullOrEmpty(label.Level) ? null : label.Level;
        var any = label.AnyOf is { Count: > 0 } a ? a : null;
        var all = label.AllOf is { Count: > 0 } l ? l : null;
        return level is null && any is null && all is null ? null : new ModelLabel { Level = level, AnyOf = any, AllOf = all };
    }
}

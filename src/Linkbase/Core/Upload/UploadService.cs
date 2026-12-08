using Linkbase.Core.History;
using Linkbase.Core.Models;
using Linkbase.Core.Records;
using Linkbase.Core.Security;
using Linkbase.Data;
using Microsoft.EntityFrameworkCore;

namespace Linkbase.Core.Upload;

// A file attached to a record, for its page. CanFetch is false when the destination gave no way to get it back.
public sealed record Attachment(long Id, string FileName, long SizeBytes, string? SentBy, string? Label, DateTimeOffset At, bool CanFetch, string? Destination, bool InDatabase);

// What an attach did. Message is for the person.
public sealed record UploadOutcome(bool Succeeded, string Message);

// What the record page needs to know about this deployment's attaching. Files can be attached where a destination is registered,
// where files are kept in the database (Upload:Store:Database), or both. With neither, the feature is off.
public sealed record UploadOptions(IReadOnlyList<(string Id, string Name)> Destinations, bool StoreInDatabase, ModelSecurity? Security, bool CanLabel, int MaxBytes)
{
    public bool Available => Destinations.Count > 0 || StoreInDatabase;
}

// Attaches a file to a record. The file belongs to the record. Where it is kept is the deployment's choice, and the two ways work
// on their own or together:
//
//   a destination      Linkbase hands the file to a registered destination (which may be an address anywhere) and keeps the
//                      reference it gave back to fetch it again.
//   Upload:Store:Database (default false)  Linkbase keeps the bytes itself, in upload_content.
//
// With neither, nobody can attach a file. A line in upload_log says which record the file belongs to, who attached it and with which
// label, and lists it on the record's page. Two more settings:
//
//   Upload:SendLabel   (default true)  the label the person chose travels with the file to the destination.
//   Upload:KeepLog     (default true)  the line is kept when the file only goes to a destination. A file kept in the
//                                      database always has its line, or it could not be listed.
//
// Only a label the person could themselves see can be chosen, so nobody labels a file above their own grants.
public sealed class UploadService(
    IEnumerable<IFileDestination> destinations, IConfiguration configuration, IDbContextFactory<LinkbaseDbContext> contextFactory,
    LabelRepository labels, IViewerResolver viewers, ICurrentUserAccessor users, CurrentModel model)
{
    public const int DefaultMegabytes = 10;
    public const int MaxFileName = 200;
    private readonly List<IFileDestination> _destinations = destinations.ToList();

    private bool SendLabel => configuration.GetValue("Upload:SendLabel", true);
    private bool StoreInDatabase => configuration.GetValue("Upload:Store:Database", false);
    private bool KeepLog => configuration.GetValue("Upload:KeepLog", true);
    private int MaxBytes => Math.Clamp(configuration.GetValue("Upload:MaxMegabytes", DefaultMegabytes), 1, 200) * 1024 * 1024;

    public async Task<UploadOptions> OptionsAsync(CancellationToken cancellationToken = default)
    {

        var security = await labels.SettingsAsync(cancellationToken);
        var canLabel = security is { Enabled: true } && SendLabel;
        return new UploadOptions(_destinations.Select(d => (d.Id, d.Name)).ToList(), StoreInDatabase, security, canLabel, MaxBytes);
    }

    public async Task<UploadOutcome> AttachAsync(string nodeId, string fileName, string? contentType, byte[] content, string? destinationId, LabelValue? label,
        CancellationToken cancellationToken = default)
    {
        var options = await OptionsAsync(cancellationToken);
        fileName = Path.GetFileName((fileName ?? "").Replace('\\', '/')).Trim();
        if (fileName.Length is 0 or > MaxFileName || fileName.Any(char.IsControl))
        {
            return new UploadOutcome(false, $"The file name must be 1 to {MaxFileName} characters.");
        }

        if (content.Length == 0)
        {
            return new UploadOutcome(false, "The file is empty.");
        }

        if (content.Length > options.MaxBytes)
        {
            return new UploadOutcome(false, $"The file is over the {options.MaxBytes / 1024 / 1024} MB limit.");
        }

        if (!options.Available)
        {
            return new UploadOutcome(false, "No place to keep attached files is set up.");
        }

        // An empty id means keep it here only; none means the only destination, if there is exactly one.
        IFileDestination? destination = destinationId switch
        {
            "" => null,
            null => _destinations.Count == 1 ? _destinations[0] : null,
            _ => _destinations.FirstOrDefault(d => d.Id == destinationId),
        };
        var wanted = destinationId is not "" && (destinationId is not null || _destinations.Count > 0);
        if (destination is null && (wanted || !options.StoreInDatabase))
        {
            return new UploadOutcome(false, "Choose where to send the file.");
        }

        var chosen = options.CanLabel ? NonEmpty(label) : null;
        if (chosen is not null && await CheckLabelAsync(options.Security!, chosen, cancellationToken) is { } problem)
        {
            return new UploadOutcome(false, problem);
        }

        var attached = await FindAttachedAsync(nodeId, cancellationToken);
        if (attached is null)
        {
            return new UploadOutcome(false, "That record isn't there, or you can't see it.");
        }

        var user = (await users.GetAsync(cancellationToken)).Id;
        var type = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType;
        var sentWith = SendLabel ? chosen : null;
        var result = new UploadResult(true);
        if (destination is not null)
        {
            try
            {
                result = await destination.SendAsync(new UploadRequest(fileName, type, content, model.Info.Key, user, sentWith, attached), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A failed send is told to the person, with what the address said, never a stack trace.
                result = new UploadResult(false, ex is HttpRequestException ? ex.Message : "The destination couldn't be reached.");
            }
        }

        // A file kept here is attached even when the destination failed; the person is told which half didn't work.
        var stored = options.StoreInDatabase;
        var ok = stored || result.Succeeded;
        if (stored || KeepLog)
        {
            var logged = await LogAsync(fileName, content.Length, type, destination?.Id, user, chosen, ok, result.Succeeded ? null : result.Detail,
                attached.Id, result.Reference, stored ? content : null, cancellationToken);
            ok &= logged || !stored;
        }

        if (!ok)
        {
            return new UploadOutcome(false, stored ? $"{fileName} wasn't attached: it couldn't be stored." : $"{fileName} wasn't attached: {result.Detail}");
        }

        var where = (stored, destination) switch
        {
            (true, not null) when result.Succeeded => $"kept here and sent to {destination.Name}",
            (true, not null) => $"kept here, but sending to {destination.Name} failed: {result.Detail}",
            (true, null) => "kept here",
            _ => $"sent to {destination!.Name}",
        };
        return new UploadOutcome(true, $"Attached {fileName} to {attached.Name} ({where}).");
    }

    // The files attached to a record, newest first. Nothing if this person can't see the record,
    // and only files whose own label they could see, so a file labelled above them is not even listed. Needs Upload:KeepLog.
    public async Task<IReadOnlyList<Attachment>> AttachmentsAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        if (await FindAttachedAsync(nodeId, cancellationToken) is null)
        {
            return [];
        }

        var security = await labels.SettingsAsync(cancellationToken);
        var viewer = security is { Enabled: true } ? await viewers.ResolveAsync(security, cancellationToken) : null;
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        List<AttachmentRow> rows;
        try
        {
            rows = await db.UploadLogs.AsNoTracking().Where(l => l.Succeeded && l.NodeId == nodeId).OrderByDescending(l => l.Id).Take(200)
                .Select(l => new AttachmentRow(l.Id, l.FileName, l.SizeBytes, l.SentBy, l.LabelLevel, l.LabelAnyOf, l.LabelAllOf, l.CreatedAt, l.Reference != null || l.StoredInDatabase, l.Destination, l.StoredInDatabase))
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (IsMissingTable(ex))
        {
            return [];
        }

        return rows.Where(r => CanSeeFile(security, viewer, r.LabelLevel, r.LabelAnyOf, r.LabelAllOf))
            .Select(r => new Attachment(r.Id, r.FileName, r.SizeBytes, r.SentBy, Describe(r.LabelLevel, r.LabelAnyOf, r.LabelAllOf), r.At, r.CanFetch, r.Destination, r.InDatabase)).ToList();
    }

    // Gets a listed file back from the destination that holds it, only if this person could list it. Null for anything else,
    // so a missing file and one they may not see look the same.
    public async Task<FetchedFile?> FetchAsync(long id, CancellationToken cancellationToken = default)
    {
        UploadLog? row;
        await using (var db = await contextFactory.CreateDbContextAsync(cancellationToken))
        {
            try
            {
                row = await db.UploadLogs.AsNoTracking().SingleOrDefaultAsync(l => l.Id == id && l.Succeeded && (l.Reference != null || l.StoredInDatabase), cancellationToken);
            }
            catch (Exception ex) when (IsMissingTable(ex))
            {
                return null;
            }
        }

        var nodeId = row?.NodeId;
        if (row is null || nodeId is null || !(await AttachmentsAsync(nodeId, cancellationToken)).Any(a => a.Id == id))
        {
            return null;
        }

        if (row.StoredInDatabase)
        {
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var bytes = await db.UploadContents.AsNoTracking().Where(c => c.UploadId == id).Select(c => c.Content).SingleOrDefaultAsync(cancellationToken);
            return bytes is null ? null : new FetchedFile(row.FileName, row.ContentType ?? "application/octet-stream", bytes);
        }

        var destination = _destinations.FirstOrDefault(d => d.Id == row.Destination);
        if (destination is null)
        {
            return null;
        }

        try
        {
            return await destination.FetchAsync(row.Reference!, MaxBytes, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private static bool CanSeeFile(ModelSecurity? security, Viewer? viewer, string? level, string? anyOf, string? allOf)
    {
        if (security is not { Enabled: true } || viewer is null)
        {
            return true;
        }

        var rank = level is { Length: > 0 } ? security.LevelRank(level) : 0;
        var label = new Label(rank < 0 ? int.MaxValue : rank, anyOf?.Split(',', StringSplitOptions.RemoveEmptyEntries), allOf?.Split(',', StringSplitOptions.RemoveEmptyEntries));
        return VisibilityRule.CanSee(security, viewer, label);
    }

    private sealed record AttachmentRow(long Id, string FileName, long SizeBytes, string? SentBy, string? LabelLevel, string? LabelAnyOf, string? LabelAllOf, DateTimeOffset At, bool CanFetch, string? Destination, bool InDatabase);

    private async Task<AttachedRecord?> FindAttachedAsync(string id, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Nodes.AsNoTracking().Where(n => n.Id == id).Select(n => new AttachedRecord(n.Id, n.Type, n.Name)).SingleOrDefaultAsync(cancellationToken);
    }

    private static LabelValue? NonEmpty(LabelValue? label) =>
        label is null || (string.IsNullOrEmpty(label.Level) && label.AnyOf.Count == 0 && label.AllOf.Count == 0) ? null : label;

    // A label has to use the model's own values and only ones the sender holds, since a label above their grants would be a file
    // they couldn't see themselves. The database enforces the same for a record; here it covers a label that only travels.
    private async Task<string?> CheckLabelAsync(ModelSecurity security, LabelValue label, CancellationToken cancellationToken)
    {
        var viewer = await viewers.ResolveAsync(security, cancellationToken);
        if (!string.IsNullOrEmpty(label.Level))
        {
            var rank = security.LevelRank(label.Level);
            if (rank < 0)
            {
                return $"'{label.Level}' isn't one of the model's {security.Level?.Name ?? "levels"}.";
            }

            if (rank > viewer.Level)
            {
                return $"You can't label a file {label.Level}, which is above your own access.";
            }
        }

        foreach (var (values, part, held) in new[] { (label.AnyOf, security.AnyOf, viewer.AnyOf), (label.AllOf, security.AllOf, viewer.AllOf) })
        {
            if (values.Count > 0 && part is null)
            {
                return "That label uses a part this model doesn't have.";
            }

            foreach (var value in values)
            {
                if (part!.Values is { Count: > 0 } known && !known.Contains(value))
                {
                    return $"'{value}' isn't one of the model's {part.Name} values.";
                }

                if (!held.Contains(value))
                {
                    return $"You can't use {value}, which you don't hold yourself.";
                }
            }
        }

        return null;
    }

    // Returns whether the line (and the content, when given) were saved.
    private async Task<bool> LogAsync(string fileName, int size, string contentType, string? destination, string? user, LabelValue? label, bool ok, string? detail,
        string nodeId, string? reference, byte[]? content, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var row = new UploadLog
        {
            FileName = fileName,
            SizeBytes = size,
            ContentType = contentType,
            Destination = destination,
            SentBy = user,
            LabelLevel = label?.Level,
            LabelAnyOf = label is { AnyOf.Count: > 0 } ? string.Join(",", label.AnyOf) : null,
            LabelAllOf = label is { AllOf.Count: > 0 } ? string.Join(",", label.AllOf) : null,
            Succeeded = ok,
            Detail = detail is { Length: > 300 } ? detail[..300] : detail,
            NodeId = nodeId,
            Reference = reference,
            StoredInDatabase = content is not null,
        };
        db.UploadLogs.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (content is not null)
            {
                db.UploadContents.Add(new UploadContent { UploadId = row.Id, Content = content });
                await db.SaveChangesAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch (Exception ex) when (IsMissingTable(ex))
        {
            // A model that hasn't been migrated yet has no log. A file that only went to a destination has gone, so say nothing more.
            return false;
        }
    }

    // `model migrate` adds upload_log. Until a model has it, attaching works and the list on a record is empty.
    private static bool IsMissingTable(Exception ex) =>
        ex is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UndefinedTable }
        || ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UndefinedTable };

    private static string? Describe(string? level, string? any, string? all)
    {
        var parts = new List<string>();
        if (level is { Length: > 0 }) parts.Add(level);
        if (any is { Length: > 0 }) parts.Add($"any of {any}");
        if (all is { Length: > 0 }) parts.Add($"all of {all}");
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }
}

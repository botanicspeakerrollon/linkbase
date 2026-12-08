namespace Linkbase.Core.Upload;

using Linkbase.Core.Security;

// What a destination is given: the file, who attached it and, when the deployment sends labels, the label they chose.
// AttachedTo is the record the file belongs to. Label is null when the model has no security, none was chosen, or Upload:SendLabel is off.
public sealed record UploadRequest(string FileName, string ContentType, byte[] Content, string Model, string? SentBy, LabelValue? Label, AttachedRecord AttachedTo);

// A record a file is attached to: its id, its type and its name.
public sealed record AttachedRecord(string Id, string Type, string Name);

// What a destination says happened. Detail is a short message for the log, never the file's content. Reference is whatever the
// destination needs to give the file back later (an address, an id); the log keeps it, and it is never shown to people.
public sealed record UploadResult(bool Succeeded, string? Detail = null, string? Reference = null);

// A file got back from a destination.
public sealed record FetchedFile(string FileName, string ContentType, byte[] Content);

// Somewhere an attached file goes. A client registers one or more at start-up, so what that means is theirs to write:
//
//   services.AddFileDestination<MyDestination>();
//
// A destination reads its own settings and secrets (see HttpFileDestination) and reports a failure in its result.
// Anything it throws is caught and logged as a failure, so the person is told the file didn't go.
public interface IFileDestination
{
    // Stable and short: the log records it, and the Upload:Destination setting can name it.
    string Id { get; }

    // What people see in the list of places a file can go.
    string Name { get; }

    Task<UploadResult> SendAsync(UploadRequest request, CancellationToken cancellationToken);

    // Gives back a file this destination was sent, by the Reference it returned. Optional: a destination that can't returns null,
    // and the file is listed but can't be downloaded. Linkbase checks the person may see the record and the label first.
    Task<FetchedFile?> FetchAsync(string reference, int maxBytes, CancellationToken cancellationToken) => Task.FromResult<FetchedFile?>(null);
}

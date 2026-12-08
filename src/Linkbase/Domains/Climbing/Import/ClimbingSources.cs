namespace Linkbase.Domains.Climbing.Import;

// Where climbing's logbook loads come from, as their import batches and external ids store it.
public static class ClimbingSources
{
    public const string Ukc = "ukc";

    public const string MountainProject = "mountain_project";

    public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>
    {
        [Ukc] = "UKC",
        [MountainProject] = "Mountain Project",
    };
}

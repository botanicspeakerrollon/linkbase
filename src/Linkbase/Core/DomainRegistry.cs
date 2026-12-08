using Linkbase.Data;

namespace Linkbase.Core;

// The domain modules this app is made of, as the core sees them. The composition root builds one from the modules it
// links in (Linkbase.Domains.RegisteredDomains) and registers it, so nothing in the core reaches for a domain by name.
public sealed class DomainRegistry
{
    public DomainRegistry(IEnumerable<IDomainModule> modules)
    {
        All = modules.ToList();
        LabelsNamedAfterParent = All.SelectMany(d => d.LabelsNamedAfterParent).ToArray();
        LongTextProperties = All.SelectMany(d => d.LongTextProperties).ToArray();
        _sourceNames = DataSources.Names.Concat(All.SelectMany(d => d.SourceNames)).ToDictionary();
    }

    private readonly Dictionary<string, string> _sourceNames;

    public IReadOnlyList<IDomainModule> All { get; }

    public IReadOnlyList<string> Keys => All.Select(d => d.Key).ToList();

    public string[] LabelsNamedAfterParent { get; }

    public string[] LongTextProperties { get; }

    // The name people see for where an import or an external id came from: the core's own, then each domain's. One nobody
    // names, such as a source of a domain no longer linked in, shows as stored.
    public string SourceName(string source) => _sourceNames.GetValueOrDefault(source, source);

    // The domains a model uses, by key.
    public IEnumerable<IDomainModule> Used(IReadOnlyCollection<string> keys) => All.Where(d => keys.Contains(d.Key));
}

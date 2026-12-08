namespace Linkbase.Core.Extraction;

// Text and questions go to the model provider, so an administrator can turn off everything that sends them with
// Extraction:Enabled. Pages ask this before creating any of it. It is on unless the setting says false.
public static class ExtractionSettings
{
    public static bool Enabled(IConfiguration configuration) =>
        !string.Equals(configuration["Extraction:Enabled"], "false", StringComparison.OrdinalIgnoreCase);
}

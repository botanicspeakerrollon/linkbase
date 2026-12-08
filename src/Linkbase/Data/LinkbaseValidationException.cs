namespace Linkbase.Data;

public sealed class LinkbaseValidationException(string message) : Exception(message)
{
    // The refusal is only about values that would be lost, so asking again to discard them will do it.
    public bool CanDiscard { get; init; }
}

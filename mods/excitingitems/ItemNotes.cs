using GameServer.Core.Protocol.Instance;

/// <summary>
/// Keeps Exciting Items' canonical English note state out of the player-facing tooltip.
/// The state lives in Item.ContentData (server-only, saved with the item); Item.Note is
/// rebuilt as Simplified Chinese display text. Old items with a state note in Item.Note
/// remain readable through the fallback in State() and migrate when the mod next writes them.
/// </summary>
static class ItemNotes
{
    const string StateKey = "excitingitems.note.v1";

    public static string? State(Item item) =>
        item.ContentData is { } data && data.TryGetValue(StateKey, out string? state) ? state : item.Note;

    public static bool Has(Item item, string canonicalFragment) =>
        State(item)?.Contains(canonicalFragment, StringComparison.Ordinal) == true;

    public static Item With(Item item, string? canonical, string? display)
    {
        string? state = string.IsNullOrEmpty(canonical) ? null : canonical;
        var data = item.ContentData is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(item.ContentData, StringComparer.Ordinal);
        if (state is null) data.Remove(StateKey);
        else data[StateKey] = state;
        return item with
        {
            ContentData = data.Count > 0 ? data : null,
            Note = state is null ? null : display ?? "",
        };
    }

    public static Item Append(Item item, string canonicalLine, string displayLine)
    {
        string? canonical = WithLine(State(item), canonicalLine);
        string? display = WithLine(item.Note, displayLine);
        return With(item, canonical, display);
    }

    public static string WithLine(string? note, string line) =>
        string.IsNullOrEmpty(note) ? line : note + "\n" + line;

    public static string? Replace(string? note, string oldText, string newText) =>
        note?.Replace(oldText, newText, StringComparison.Ordinal);
}

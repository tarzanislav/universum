using System.Globalization;
using Universum.Core.Text;

namespace Universum.Core.Library.Tmdb;

/// <summary>
/// Zásobník ČSFD (owner, 17. 12. 2026): a pinned note of Poznámky – a note of the system, it cannot go to the bin – with
/// the films and series of ČSFD picked by a click on "Do UNIVERSUM" on their pages; never by itself. Each title a line
/// "[Názov (rok)](odkaz na ČSFD)", by the alphabet; the owner's own lines stay above them. Only a list – nothing else in
/// UNIVERSUM takes titles from it (the owner's choice).
/// </summary>
public static class CsfdTray
{
    /// <summary>The mark (Uid) of the note.</summary>
    public const string NoteUid = "universum-zasobnik-csfd";

    private static readonly CompareInfo Slovak = CultureInfo.GetCultureInfo("sk-SK").CompareInfo;

    /// <summary>Whether a note is the Zásobník ČSFD.</summary>
    public static bool IsNote(string? uid) => uid == NoteUid;

    /// <summary>The line of a title: "[Vymyslený film (2026)](https://www.csfd.cz/film/12345/)".</summary>
    public static string Line(CsfdPage page) => WebLinks.Named(page.Display, page.Link);

    /// <summary>
    /// The note with a title added (a title already there – the same ČSFD number – is replaced by the newer name); the
    /// owner's own lines first, then the titles by the alphabet.
    /// </summary>
    public static string Add(string? note, CsfdPage page)
    {
        var lines = Lines(note).Where(l => IdOf(l) != page.CsfdId).Append(Line(page)).ToList();
        var own = lines.Where(l => IdOf(l) is null);
        var titles = lines.Where(l => IdOf(l) is not null).OrderBy(Name, Comparer<string>.Create((a, b) => Slovak.Compare(a, b, CompareOptions.IgnoreCase)));
        return string.Join('\n', own.Concat(titles));
    }

    /// <summary>The ČSFD numbers of the titles in the note, in its order.</summary>
    public static IReadOnlyList<int> Read(string? note) => [.. Lines(note).Select(IdOf).OfType<int>()];

    // the ČSFD number of a line with a link to a title of ČSFD; null for any other line
    private static int? IdOf(string line)
    {
        foreach (var piece in WebLinks.Split(line))
        {
            if (piece.Link is { } link && TmdbTray.IsCsfdHost(link.Host) && TmdbTray.CsfdFilm().Match(link.AbsolutePath) is { Success: true } film &&
                int.TryParse(film.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
            {
                return id;
            }
        }

        return null;
    }

    // the name a line shows (its link's name, else the line)
    private static string Name(string line) => WebLinks.Split(line).FirstOrDefault(p => p.Link is not null)?.Text ?? line;

    private static List<string> Lines(string? note) =>
        [.. (note ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Where(l => l.Trim().Length > 0)];
}

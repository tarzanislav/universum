using Universum.Core.Library;
using Universum.Core.Media;

namespace Universum.Core.Batch;

/// <summary>How a decision of Prehľad was made (owner, 9. 12. 2026).</summary>
public enum OverviewState
{
    /// <summary>A – UNIVERSUM knows it surely (speech heard surely, the speech of a series, the text of subtitles…); used by itself.</summary>
    Sure,

    /// <summary>⚠ – the most probable; chosen already, taken by "Prijímam" (by itself with Full automatic decisions).</summary>
    Probable,

    /// <summary>Nothing can be chosen – the file waits for the user; the other files are processed.</summary>
    Waiting,
}

/// <summary>What a line of Prehľad is about.</summary>
public enum OverviewTopic
{
    /// <summary>The language of a track (<see cref="OverviewEntry.Slot"/>, <see cref="OverviewEntry.Evidence"/>).</summary>
    Language,

    /// <summary>A track without a language and nothing that tells it.</summary>
    LanguageUnknown,

    /// <summary>Two or more pictures: the largest stays (<see cref="OverviewEntry.Slot"/> is the one kept).</summary>
    Pictures,

    /// <summary>A file without sound: processed as it is.</summary>
    NoAudio,

    /// <summary>A track of the template is missing: processed without it (<see cref="OverviewEntry.Detail"/> the slot).</summary>
    MissingTrack,

    /// <summary>The same episode as another file (<see cref="OverviewEntry.Detail"/>): both, the second with a number.</summary>
    DuplicateEpisode,

    /// <summary>TMDB does not know the episode: processed by the name.</summary>
    UnknownEpisode,

    /// <summary>Another series than the folder's (<see cref="OverviewEntry.Detail"/>): processed by the name.</summary>
    OtherSeries,

    /// <summary>A file named like an episode among films: processed as a film.</summary>
    EpisodeAmongFilms,

    /// <summary>The kind guessed from the names (<see cref="OverviewEntry.Kind"/>).</summary>
    Kind,

    /// <summary>A file outside MOVIES and TVSHOWS: the most probable kind (<see cref="OverviewEntry.Kind"/>).</summary>
    NotSorted,

    /// <summary>The title suggested (<see cref="OverviewEntry.Detail"/> its folder name).</summary>
    Title,

    /// <summary>No title found, or the one found cannot be used (<see cref="OverviewEntry.Detail"/> why).</summary>
    TitleMissing,

    /// <summary>The episode number suggested (<see cref="OverviewEntry.Detail"/> S01E05).</summary>
    Episode,

    /// <summary>No episode number.</summary>
    EpisodeMissing,

    /// <summary>Season 00 or a regular season: the suggested one (<see cref="OverviewEntry.Detail"/> S00E02).</summary>
    Season,

    /// <summary>An extra (trailer, sample): not processed.</summary>
    Extra,

    /// <summary>The path in the library would be too long.</summary>
    PathTooLong,

    /// <summary>The file is in a MEGA batch (<see cref="OverviewEntry.Detail"/>), written by it.</summary>
    InMegaBatch,
}

/// <summary>One decision of Prehľad for one file (alike lines of several files are joined by the window).</summary>
public sealed record OverviewEntry(OverviewState State, OverviewTopic Topic, BatchItem Item)
{
    public SlotKey? Slot { get; init; }

    public LanguageEvidence? Evidence { get; init; }

    public string? Detail { get; init; }

    public MediaKind? Kind { get; init; }
}

/// <summary>
/// Prehľad of Hromadné spracovanie (owner, 9. 12. 2026 – "Analyzovať → Prijímam a spustiť → Overiť výsledok"): what
/// UNIVERSUM decided for each file – surely (A), as the most probable (⚠, taken by "Prijímam") or nothing (waits). The
/// user's own choices and what the file says itself are not listed.
/// </summary>
public static class BatchOverview
{
    // the sources of what UNIVERSUM found itself (the file and the name of a track tell it plainly)
    private static readonly HashSet<EvidenceSource> Found =
        [EvidenceSource.Speech, EvidenceSource.SpeechCheck, EvidenceSource.SubtitleText, EvidenceSource.SubtitleAnalysis, EvidenceSource.Similarity];

    public static IReadOnlyList<OverviewEntry> Of(IReadOnlyList<BatchItem> items, LibraryJob? library)
    {
        var entries = new List<OverviewEntry>();
        foreach (var item in items.Where(i => i.Status != BatchStatus.Unchanged && i.AlreadyInLibraryAt is null))
        {
            var path = item.File.Path;
            if (item.Reasons.FirstOrDefault(r => r.Kind == ReviewReasonKind.InMegaBatch) is { } mega)
            {
                entries.Add(new OverviewEntry(OverviewState.Sure, OverviewTopic.InMegaBatch, item) { Detail = mega.Detail });
                continue;
            }

            if (item.Reasons.Any(r => r.Kind == ReviewReasonKind.ExtraFile))
            {
                entries.Add(new OverviewEntry(OverviewState.Sure, OverviewTopic.Extra, item));
                continue;
            }

            Languages(item, entries);
            foreach (var reason in item.Reasons)
            {
                if (Reason(item, reason, library) is { } entry)
                {
                    entries.Add(entry);
                }
            }
        }

        return entries;
    }

    /// <summary>The files that wait for the user (nothing can be chosen for them).</summary>
    public static IReadOnlyList<BatchItem> Waiting(IReadOnlyList<OverviewEntry> entries) =>
        [.. entries.Where(e => e.State == OverviewState.Waiting).Select(e => e.Item).Distinct()];

    private static void Languages(BatchItem item, List<OverviewEntry> entries)
    {
        foreach (var (key, track) in SlotKey.Of(item.File))
        {
            if (!item.Target.Tracks.Any(t => t.TrackId == track.Id))
            {
                // left out of the result: its language does not matter
                continue;
            }

            var evidence = item.Evidence.GetValueOrDefault(key);
            if (evidence is { Source: EvidenceSource.FileDecision or EvidenceSource.GroupDecision })
            {
                continue;
            }

            if (track.Language.IsUndetermined)
            {
                if (evidence is null || evidence.Language.IsUndetermined)
                {
                    entries.Add(new OverviewEntry(OverviewState.Waiting, OverviewTopic.LanguageUnknown, item) { Slot = key });
                }
                else if (Found.Contains(evidence.Source) || !evidence.IsUsable)
                {
                    entries.Add(new OverviewEntry(evidence.IsUsable ? OverviewState.Sure : OverviewState.Probable, OverviewTopic.Language, item) { Slot = key, Evidence = evidence });
                }
            }
            else if (evidence is { Source: EvidenceSource.SpeechCheck or EvidenceSource.SubtitleAnalysis, IsUsable: true } corrected &&
                     corrected.Language.Primary != track.Language.Primary)
            {
                // the language written in the file corrected (a Czech dub written as "eng")
                entries.Add(new OverviewEntry(OverviewState.Sure, OverviewTopic.Language, item) { Slot = key, Evidence = corrected });
            }
        }
    }

    private static OverviewEntry? Reason(BatchItem item, ReviewReason reason, LibraryJob? library)
    {
        var path = item.File.Path;
        return reason.Kind switch
        {
            ReviewReasonKind.MultipleVideoTracks => new OverviewEntry(OverviewState.Probable, OverviewTopic.Pictures, item)
            {
                Slot = SlotKey.Videos(item.File).Where(v => !item.Group.Decisions.Removed.Contains(v.Key)).OrderByDescending(v => Pixels(v.Track)).Select(v => (SlotKey?)v.Key).FirstOrDefault(),
                Detail = SlotKey.Videos(item.File).Select(v => v.Track.PixelDimensions).OrderByDescending(Pixels).FirstOrDefault(),
            },
            ReviewReasonKind.NoAudio => new OverviewEntry(OverviewState.Probable, OverviewTopic.NoAudio, item),
            ReviewReasonKind.MissingRequiredSlot => new OverviewEntry(OverviewState.Probable, OverviewTopic.MissingTrack, item)
            {
                Detail = reason.TemplateSlot is { } slot ? $"{slot.Type} {slot.Language}" : null,
            },
            ReviewReasonKind.DuplicateEpisode => new OverviewEntry(OverviewState.Probable, OverviewTopic.DuplicateEpisode, item) { Detail = reason.Detail },
            ReviewReasonKind.UnknownEpisode => new OverviewEntry(OverviewState.Probable, OverviewTopic.UnknownEpisode, item),
            ReviewReasonKind.OtherSeries => new OverviewEntry(OverviewState.Probable, OverviewTopic.OtherSeries, item) { Detail = reason.Detail },
            ReviewReasonKind.EpisodeAmongFilms => new OverviewEntry(OverviewState.Probable, OverviewTopic.EpisodeAmongFilms, item),
            ReviewReasonKind.KindNotConfirmed => new OverviewEntry(OverviewState.Probable, OverviewTopic.Kind, item) { Kind = library?.KindFor(path) },
            ReviewReasonKind.NotSorted => new OverviewEntry(OverviewState.Probable, OverviewTopic.NotSorted, item) { Kind = library?.KindFor(path) },
            ReviewReasonKind.MissingTitle => library?.SuggestedTitleFor(path) is { Problem: null } suggested
                ? new OverviewEntry(OverviewState.Probable, OverviewTopic.Title, item) { Detail = suggested.FolderName, Kind = suggested.Kind }
                : new OverviewEntry(OverviewState.Waiting, OverviewTopic.TitleMissing, item) { Detail = reason.Detail ?? library?.SuggestedTitleFor(path)?.Problem },
            ReviewReasonKind.MissingEpisode => library?.EpisodeFor(path) is ({ } number, _)
                ? new OverviewEntry(OverviewState.Probable, OverviewTopic.Episode, item) { Detail = number.ToString() }
                : new OverviewEntry(OverviewState.Waiting, OverviewTopic.EpisodeMissing, item),
            ReviewReasonKind.SeasonQuestion => library?.EpisodeSuggestions.GetValueOrDefault(path) is { } season
                ? new OverviewEntry(OverviewState.Probable, OverviewTopic.Season, item) { Detail = season.ToString() }
                : new OverviewEntry(OverviewState.Waiting, OverviewTopic.EpisodeMissing, item),
            ReviewReasonKind.PathTooLong => new OverviewEntry(OverviewState.Waiting, OverviewTopic.PathTooLong, item),
            _ => null,
        };
    }

    internal static long Pixels(MediaTrack track) => Pixels(track.PixelDimensions);

    private static long Pixels(string? dimensions) =>
        dimensions?.Split('x') is [var w, var h] && long.TryParse(w, out var width) && long.TryParse(h, out var height) ? width * height : 0;
}

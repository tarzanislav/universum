using Universum.Core.Media;

namespace Universum.Core.Batch;

/// <summary>One audio track to listen to: in one file for that file alone, or in a group's first file for the whole group.</summary>
/// <param name="Check">The language is written in the file and only checked by the speech (owner, 9. 12. 2026).</param>
public sealed record SpeechTarget(BatchGroup Group, MediaFile File, SlotKey Key, MediaTrack Track, bool ForGroup, bool Check = false);

/// <summary>Which audio tracks to listen to, and the found language kept where it belongs (owner, 28. 10. 2026).</summary>
/// <remarks>
/// The films of one structure group may be spoken in different languages, so each film is listened to on its own;
/// a series is spoken alike, so one episode (the group's first file) speaks for its group, as does a group of one
/// file. Files the user selects are always listened to one by one. A track whose language the file, its name, the
/// user or an earlier hearing already gives is not listened to again.
/// </remarks>
public static class SpeechTargets
{
    /// <summary>Whole groups: films file by file, a series (or a group of one file) through its first file.</summary>
    public static (IReadOnlyList<SpeechTarget> Targets, int Known) ForGroups(IEnumerable<BatchGroup> groups, bool series)
    {
        var candidates = groups.SelectMany(group => series || group.Files.Count == 1
            ? Tracks(group, group.Representative, forGroup: true)
            : group.Files.SelectMany(file => Tracks(group, file, forGroup: false)));
        return Split(candidates);
    }

    /// <summary>The files the user selected, each on its own.</summary>
    public static (IReadOnlyList<SpeechTarget> Targets, int Known) ForFiles(IEnumerable<(BatchGroup Group, MediaFile File)> files) =>
        Split(files.SelectMany(f => Tracks(f.Group, f.File, forGroup: false)));

    /// <summary>Keeps a heard language as a suggestion of the group or of the one file.</summary>
    public static void Keep(SpeechTarget target, LanguageEvidence suggestion)
    {
        if (target.ForGroup)
        {
            target.Group.Suggestions[target.Key] = suggestion;
        }
        else
        {
            target.Group.SuggestForFile(target.File.Path, target.Key, suggestion);
        }
    }

    /// <summary>The track's language is already given and it is not listened to.</summary>
    public static bool IsKnown(SpeechTarget target)
    {
        var (group, file, key, track, forGroup, _) = target;
        return !track.Language.IsUndetermined || LanguageGuess.FromName(track.Name) is not null ||
               group.Decisions.Languages.ContainsKey(key) ||
               (forGroup
                   ? group.Suggestions.TryGetValue(key, out var suggestion) && suggestion.Source == EvidenceSource.Speech
                   : group.Decisions.FileLanguage(file.Path, key) is not null || group.FileSuggestion(file.Path, key) is not null);
    }

    /// <summary>
    /// The audio tracks whose language the file writes, to be checked by their speech (owner, 9. 12. 2026: a Czech dub
    /// written as "eng"): each film on its own; a series (or a group of one file) through a sample – its first, middle
    /// and last file; a track the user decided, or one checked already, is left out.
    /// </summary>
    public static IReadOnlyList<SpeechTarget> Checks(IEnumerable<BatchGroup> groups, bool series) =>
        [.. groups.SelectMany(group => (series || group.Files.Count == 1 ? Sample(group.Files) : group.Files).SelectMany(file => Written(group, file)))];

    /// <summary>The written languages of the files the user selected, each checked on its own.</summary>
    public static IReadOnlyList<SpeechTarget> ChecksOf(IEnumerable<(BatchGroup Group, MediaFile File)> files) =>
        [.. files.SelectMany(f => Written(f.Group, f.File)).DistinctBy(t => (t.File.Path, t.Key))];

    /// <summary>
    /// The files of a series to be checked after its sample: when the speech of a sampled file surely said another
    /// language than the written one, every other file of its group is checked too.
    /// </summary>
    public static IReadOnlyList<SpeechTarget> ChecksToFollow(IEnumerable<BatchGroup> groups) =>
        [.. groups.Where(Contradicted).SelectMany(group => group.Files.SelectMany(file => Written(group, file)))];

    /// <summary>
    /// Keeps what the speech said of a track with a written language: the language when it was heard surely (two or
    /// more pieces, all alike, no doubt) – else nothing sure. Czech against Slovak is not told on these few pieces: a
    /// written Czech heard as Slovak (or the other way) stays as written.
    /// </summary>
    public static LanguageTag? KeepCheck(SpeechTarget target, Speech.SpokenLanguageResult result)
    {
        var sure = result is { Language: { } code, Doubt: null } && result.Pieces.Count(p => p.Language is not null && p.Probability >= Speech.SpokenLanguage.MinimumProbability) >= 2
            ? LanguageTag.FromCode(code)
            : (LanguageTag?)null;
        if (sure is { IsCzechOrSlovak: true } && target.Track.Language.IsCzechOrSlovak)
        {
            sure = target.Track.Language;
        }

        target.Group.KeepSpeechCheck(target.File.Path, target.Key, sure);
        return sure;
    }

    // the first, middle and last file (fewer when there are fewer)
    private static IEnumerable<MediaFile> Sample(IReadOnlyList<MediaFile> files) =>
        files.Count <= 3 ? files : new[] { files[0], files[files.Count / 2], files[^1] }.Distinct();

    // the file's own sounds with a written language, not decided by the user and not checked yet
    private static IEnumerable<SpeechTarget> Written(BatchGroup group, MediaFile file) =>
        SlotKey.Of(file).Where(x => x.Key.Type == TrackType.Audio && x.Track.ExternalFile is null && x.Track.Encode is null && !x.Track.Language.IsUndetermined &&
                                    !group.Decisions.Languages.ContainsKey(x.Key) && group.Decisions.FileLanguage(file.Path, x.Key) is null &&
                                    !group.IsSpeechChecked(file.Path, x.Key))
            .Select(x => new SpeechTarget(group, file, x.Key, x.Track, ForGroup: false, Check: true));

    // a sampled file of the group whose speech surely said another language than the written one
    private static bool Contradicted(BatchGroup group) =>
        group.Files.Any(file => SlotKey.Of(file).Any(x => x.Key.Type == TrackType.Audio && !x.Track.Language.IsUndetermined &&
                                                          group.SpeechCheck(file.Path, x.Key) is { } heard && heard.Primary != x.Track.Language.Primary));

    // the audio tracks without a language in the file
    private static IEnumerable<SpeechTarget> Tracks(BatchGroup group, MediaFile file, bool forGroup) =>
        // the file's own sounds (a sound added or written anew in the studio has its language from there)
        SlotKey.Of(file).Where(x => x.Key.Type == TrackType.Audio && x.Track.ExternalFile is null && x.Track.Language.IsUndetermined)
            .Select(x => new SpeechTarget(group, file, x.Key, x.Track, forGroup));

    private static (IReadOnlyList<SpeechTarget>, int) Split(IEnumerable<SpeechTarget> candidates)
    {
        var all = candidates.DistinctBy(t => (t.File.Path, t.Key)).ToList();
        var targets = all.Where(t => !IsKnown(t)).ToList();
        return (targets, all.Count - targets.Count);
    }
}

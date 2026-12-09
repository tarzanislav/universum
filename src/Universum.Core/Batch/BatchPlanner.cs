using Universum.Core.IO;
using Universum.Core.Library;
using Universum.Core.Media;
using Universum.Core.Planning;
using Universum.Core.Rules;
using Universum.Core.Templates;
using Universum.Core.Text;

namespace Universum.Core.Batch;

/// <summary>
/// Turns an analysed folder, a template and the users' group decisions into a simulation: what will happen with each
/// file and why some files need review. Nothing is written here.
/// </summary>
public static class BatchPlanner
{
    /// <summary>Share of subtitles below which a track is suggested as forced (compared with a full track).</summary>

    /// <param name="library">Titles and episodes for the library; without it the items have no place (rules only).</param>
    /// <param name="reserved">
    /// Files (full paths) of open MEGA batches with the batch's name (owner, 29. 10. 2026): shown as "v dávke N" and never
    /// written by this run – a file belongs to one batch only.
    /// </param>
    public static IReadOnlyList<BatchItem> Plan(
        BatchAnalysis analysis, BatchTemplate template, RuleProfile? profile = null, LibraryJob? library = null,
        IReadOnlyDictionary<string, string>? reserved = null)
    {
        var items = Plan(analysis, template, profile, library);
        return reserved is null || reserved.Count == 0
            ? items
            : items.Select(i => reserved.TryGetValue(Path.GetFullPath(i.File.Path), out var batch)
                ? i with { Reasons = [.. i.Reasons, new ReviewReason(ReviewReasonKind.InMegaBatch, Detail: batch)] }
                : i).ToList();
    }

    /// <summary>
    /// Marks the files whose result is already in the library – made from the same original (by its fingerprint) into the
    /// same target and unchanged since, exactly as a run would find it (owner, 29. 10. 2026: shown at the analysis).
    /// </summary>
    /// <param name="fingerprints">Fingerprints of the originals (full path → <see cref="LibraryIndex.FingerprintAsync"/>).</param>
    public static IReadOnlyList<BatchItem> MarkAlreadyInLibrary(IReadOnlyList<BatchItem> items, LibraryIndex index, IReadOnlyDictionary<string, string> fingerprints) =>
        items.Select(i => i.NeedsWork && !i.Plan.Revision && i.Placement is { } placement &&
                          fingerprints.TryGetValue(Path.GetFullPath(i.File.Path), out var fingerprint) &&
                          index.FindPrevious(placement, fingerprint, LibraryIndex.TargetSignature(i.Target)) is { } found &&
                          found.Target == LibraryIndex.TargetSignature(i.Target)
                ? i with { AlreadyInLibraryAt = found.Path }
                : i)
            .ToList();

    private static IReadOnlyList<BatchItem> Plan(BatchAnalysis analysis, BatchTemplate template, RuleProfile? profile, LibraryJob? library)
    {
        var effective = template.Apply(profile ?? RuleProfile.Default);
        var items = analysis.Groups.SelectMany(g => g.Files.Select(f => PlanFile(f, g, template, effective, library))).ToList();
        if (library is null)
        {
            return items;
        }

        // one kind for all files: checked as before; films and series together (a sorted folder, a MEGA batch opened again)
        // are checked each among their own – a film is never taken for an episode of another series
        var kinds = items.Select(i => library.KindFor(i.File.Path)).Distinct().ToList();
        if (!library.Mixed && kinds.Count <= 1)
        {
            return (kinds.Count == 1 ? kinds[0] : library.Kind) == MediaKind.Series ? CheckEpisodes(items, library) : CheckFilms(items);
        }

        // a folder of several titles (owner, 29. 10. 2026): the episodes and the films are checked each among their own
        var series = items.Where(i => library.KindFor(i.File.Path) == MediaKind.Series).ToList();
        var checkedItems = CheckEpisodes(series, library).Concat(CheckFilms(items.Where(i => library.KindFor(i.File.Path) != MediaKind.Series).ToList()))
            .ToDictionary(i => i.File.Path, Paths.Comparer);
        return items.Select(i => checkedItems[i.File.Path]).ToList();
    }

    /// <summary>
    /// Versions of one film must be the same film: when files named after different films ("Okno (2014)", "Ticho (2010)")
    /// get the same title, the ones named otherwise go for review ("process anyway" lets them through).
    /// </summary>
    private static List<BatchItem> CheckFilms(List<BatchItem> items)
    {
        var flagged = new Dictionary<int, string>();
        foreach (var same in Enumerable.Range(0, items.Count).Where(i => items[i].Title is not null).GroupBy(i => items[i].Title!.FolderName, Paths.Comparer))
        {
            // only names that carry a title with a year ("Okno (2014)", "Ticho.2010.1080p"), not "okno-2160p"
            var own = same.Select(i => (Index: i, Guess: TitleGuess.FromName(Path.GetFileNameWithoutExtension(items[i].File.Path), MediaKind.Movie)))
                .Where(x => x.Guess is { Year: not null })
                .Select(x => (x.Index, Name: x.Guess!.Name)).ToList();
            if (own.Select(x => Words.Normalize(x.Name)).Distinct(StringComparer.Ordinal).Count() < 2)
            {
                continue;
            }

            var title = Words.Normalize(items[same.First()].Title!.Name);
            foreach (var (index, name) in own.Where(x => Words.Normalize(x.Name) != title))
            {
                flagged[index] = name!;
            }
        }

        return items.Select((item, i) => flagged.TryGetValue(i, out var name) && !item.Group.Decisions.ProcessAnyway.Contains(item.File.Path)
            ? item with { Reasons = [.. item.Reasons, new ReviewReason(ReviewReasonKind.OtherSeries, Detail: name)] }
            : item).ToList();
    }

    /// <summary>
    /// Checks across the files of a series (specification 13.5): two files of the same episode with the same description
    /// go for review, and so does a file whose name names another series than most files (one folder is one series).
    /// "Process anyway" lets a file through; a second version of an episode then gets a number (K1).
    /// </summary>
    private static List<BatchItem> CheckEpisodes(List<BatchItem> items, LibraryJob library)
    {
        var added = items.Select(_ => new List<ReviewReason>()).ToList();
        // files of further series sent together (LibraryJob.SeriesOfFile) are named after their own series
        var series = LibraryJob.SeriesNameOfFiles(items.Select(i => i.File.Path).Where(p => !library.SeriesOfFile.ContainsKey(p)), library.Root);
        for (var i = 0; i < items.Count; i++)
        {
            var path = items[i].File.Path;
            // files of further series sent together, and the titles of a folder of several, are named by their own folder
            if (library.SeriesOfFile.ContainsKey(path) || library.Mixed)
            {
                continue;
            }

            var name = Path.GetFileNameWithoutExtension(path);
            // an episode named after another series, or a film in library form ("Okno (2014)") among the episodes
            var own = EpisodeParser.FromPath(path, library.Root) is not null ? TitleGuess.FromName(name, MediaKind.Series)
                : TitleGuess.HasYearInParentheses(name) ? TitleGuess.FromName(name, MediaKind.Movie)
                : null;
            var expected = series?.Name ?? library.Series?.Name;
            if (own is not null && expected is not null && Words.Normalize(own.Name) != Words.Normalize(expected) &&
                (library.Series is null || Words.Normalize(own.Name) != Words.Normalize(library.Series.Name)))
            {
                added[i].Add(new ReviewReason(ReviewReasonKind.OtherSeries, Detail: own.Name));
            }
        }

        // files already in their place are versions kept earlier (K1); only new results are compared
        var placed = Enumerable.Range(0, items.Count)
            .Where(i => items[i] is { Placement: not null, Episode: not null } item && !item.Placement.Holds(item.File.Path, item.FileSize))
            .ToList();
        foreach (var same in placed.GroupBy(i => Path.GetFullPath(items[i].Placement!.Directory) + "\n" + items[i].Placement!.Stem + "\n" + items[i].Placement!.Sizes.Label(items[i].FileSize), Paths.Comparer))
        {
            var list = same.ToList();
            for (var a = 0; a < list.Count; a++)
            {
                for (var b = a + 1; b < list.Count; b++)
                {
                    var (x, y) = (items[list[a]], items[list[b]]);
                    if (Overlap(x.Episode!, y.Episode!))
                    {
                        added[list[a]].Add(new ReviewReason(ReviewReasonKind.DuplicateEpisode, Detail: Path.GetFileName(y.File.Path)));
                        added[list[b]].Add(new ReviewReason(ReviewReasonKind.DuplicateEpisode, Detail: Path.GetFileName(x.File.Path)));
                    }
                }
            }
        }

        return items.Select((item, i) =>
        {
            var extra = item.Group.Decisions.ProcessAnyway.Contains(item.File.Path) ? [] : added[i].DistinctBy(r => r.Kind).ToList();
            return extra.Count == 0 ? item : item with { Reasons = [.. item.Reasons, .. extra] };
        }).ToList();
    }

    private static bool Overlap(EpisodeNumber x, EpisodeNumber y) =>
        x.Season == y.Season && x.Episode <= (y.LastEpisode ?? y.Episode) && y.Episode <= (x.LastEpisode ?? x.Episode);

    public static BatchItem PlanFile(MediaFile file, BatchGroup group, BatchTemplate template, RuleProfile profile, LibraryJob? library = null)
    {
        // Úprava titulkostopy: the subtitle files added there are tracks of the file (written with it)
        var studio = group.Decisions.Studio.GetValueOrDefault(file.Path);
        if (studio is not null)
        {
            file = studio.Apply(file);
        }

        var evidence = new Dictionary<SlotKey, LanguageEvidence>();
        var languages = new Dictionary<int, LanguageTag>();
        var forced = new Dictionary<int, bool>();
        foreach (var (key, track) in SlotKey.Of(file))
        {
            if (Evidence(track, key, group, file.Path) is { } found)
            {
                evidence[key] = found;
                // owner, 9. 12. 2026: with Full automatic decisions also the most probable language is used (marked ⚠)
                if ((found.IsUsable || (profile.Automatic == AutomaticDecisions.Full && found.Confidence == Confidence.Medium && !found.Language.IsUndetermined)) &&
                    (track.Language.IsUndetermined ||
                     found.Source is EvidenceSource.FileDecision or EvidenceSource.GroupDecision or EvidenceSource.SubtitleAnalysis or EvidenceSource.SpeechCheck))
                {
                    languages[track.Id] = found.Language;
                }
            }

            if (track.Type == TrackType.Subtitles && group.Decisions.Forced.TryGetValue(key, out var isForced))
            {
                forced[track.Id] = isForced;
            }
        }

        var trackOf = SlotKey.WithVideos(file).ToDictionary(x => x.Key, x => x.Track.Id);
        // the sounds the user leaves out – never all of the file's sounds (a film without sound is no result)
        var removed = group.Decisions.Removed.Where(trackOf.ContainsKey).ToList();
        if (removed.Count(k => k.Type == TrackType.Audio) >= SlotKey.Of(file).Count(x => x.Key.Type == TrackType.Audio))
        {
            removed.RemoveAll(k => k.Type == TrackType.Audio);
        }

        // nor all of its pictures (owner, 22. 11. 2026: a cover stored as a second video track is left out, the film stays)
        if (removed.Count(k => k.Type == TrackType.Video) >= SlotKey.Videos(file).Count())
        {
            removed.RemoveAll(k => k.Type == TrackType.Video);
        }

        var decisions = new TrackDecisions
        {
            Languages = languages,
            Forced = forced,
            Removed = removed.Select(k => trackOf[k]).ToHashSet(),
            ChaptersEvery = group.Decisions.ChaptersEvery.TryGetValue(file.Path, out var every) ? every : null,
            Kept = group.Decisions.Kept.Where(k => trackOf.ContainsKey(k) && !group.Decisions.Removed.Contains(k)).Select(k => trackOf[k]).ToHashSet(),
            ToSrt = group.Decisions.ToSrt.Where(trackOf.ContainsKey).Select(k => trackOf[k]).ToHashSet(),
            Order = group.Decisions.Order.Where(trackOf.ContainsKey).Select(k => trackOf[k]).ToList(),
            Names = group.Decisions.Names.Where(n => trackOf.ContainsKey(n.Key) && n.Key.Type is TrackType.Audio or TrackType.Subtitles)
                .ToDictionary(n => trackOf[n.Key], n => n.Value),
        };
        if (studio is not null)
        {
            decisions = studio.Apply(decisions, file);
        }

        var target = UniversumRules.Apply(file, profile, decisions);
        var match = template.Evaluate(target);
        if (template.Unlisted == UnlistedTracks.Remove && match.Unlisted.Count > 0)
        {
            decisions = decisions with { Removed = decisions.Removed.Concat(match.Unlisted.Select(t => t.TrackId).Where(id => !decisions.Kept.Contains(id))).ToHashSet() };
            target = UniversumRules.Apply(file, profile, decisions);
            match = template.Evaluate(target);
        }

        var slots = SlotKey.Of(file).ToDictionary(x => x.Track.Id, x => x.Key);
        var reasons = new List<ReviewReason>();
        // owner, 9. 12. 2026: a file without sound may be processed as it is (Spracovať aj tak, Prijímam)
        foreach (var issue in target.Issues.Where(i => i.IsBlocking && !(i.Kind == RuleIssueKind.NoAudio && group.Decisions.ProcessAnyway.Contains(file.Path))))
        {
            reasons.Add(issue.Kind switch
            {
                RuleIssueKind.UndeterminedLanguage => new ReviewReason(ReviewReasonKind.UndeterminedLanguage, issue.TrackId is { } id ? slots[id] : null),
                RuleIssueKind.MultipleVideoTracks => new ReviewReason(ReviewReasonKind.MultipleVideoTracks),
                _ => new ReviewReason(ReviewReasonKind.NoAudio),
            });
        }

        if (!group.Decisions.ProcessAnyway.Contains(file.Path))
        {
            reasons.AddRange(match.MissingRequired.Select(s => new ReviewReason(ReviewReasonKind.MissingRequiredSlot, TemplateSlot: s)));
        }

        var item = new BatchItem(file, group, decisions, target, EditPlan.For(target) with { Revision = group.Decisions.Revisions.Contains(file.Path) }, match, evidence, reasons);
        return library is null ? item : Place(item, library, profile, reasons);
    }

    /// <summary>Title, episode and place in the library (specification 13.5); missing decisions become review reasons.</summary>
    private static BatchItem Place(BatchItem item, LibraryJob library, RuleProfile profile, List<ReviewReason> reasons)
    {
        var path = item.File.Path;
        var kind = library.KindFor(path);
        if (!library.KindConfirmedFor(path))
        {
            reasons.Add(new ReviewReason(ReviewReasonKind.KindNotConfirmed, Detail: kind == MediaKind.Series ? CoreText.T("seriál") : CoreText.T("filmy")));
        }

        // owner, 29. 10. 2026: in a folder sorted into MOVIES and TVSHOWS the user sorts every file (nothing is guessed)
        if (library.Unsorted.Contains(path))
        {
            reasons.Add(new ReviewReason(ReviewReasonKind.NotSorted));
        }

        var anyway = item.Group.Decisions.ProcessAnyway.Contains(path);
        if (EpisodeParser.IsExtra(path, library.Root) && !anyway)
        {
            reasons.Add(new ReviewReason(ReviewReasonKind.ExtraFile));
        }

        // films: an episode would become a version of a film
        if (kind == MediaKind.Movie && !anyway &&
            (LibraryJob.LooksLikeEpisode(path, library.Root) || EpisodeParser.SeasonOfPath(path, library.Root) is not null))
        {
            reasons.Add(new ReviewReason(ReviewReasonKind.EpisodeAmongFilms));
        }

        var title = library.TitleFor(path);
        if (title is null || title.Problem is not null)
        {
            reasons.Add(new ReviewReason(ReviewReasonKind.MissingTitle, Detail: title?.Problem));
            return item;
        }

        EpisodeNumber? episode = null;
        if (title.Kind == MediaKind.Series)
        {
            var (number, suggested) = library.EpisodeFor(path);
            if (number is null || suggested)
            {
                reasons.Add(new ReviewReason(library.SeasonQuestions.Contains(path) ? ReviewReasonKind.SeasonQuestion : ReviewReasonKind.MissingEpisode,
                    Detail: library.EpisodeDoubt(path)));
                return item with { Title = title, Episode = number };
            }

            episode = number;
            if (!library.TmdbKnows(number, path) && !item.Group.Decisions.ProcessAnyway.Contains(path))
            {
                reasons.Add(new ReviewReason(ReviewReasonKind.UnknownEpisode));
            }
        }

        var placement = library.Libraries.For(path).Place(item.Target, title, episode, profile).WithAddition(item.Group.Decisions.Additions.GetValueOrDefault(path));
        // the size as far as known: a file moved meanwhile (superrýchle, another program) stops nothing (owner, 29. 11. 2026)
        if (placement.EstimatedPathLength(item.FileSize) > LibraryNames.MaxPathLength)
        {
            reasons.Add(new ReviewReason(ReviewReasonKind.PathTooLong));
        }

        return item with { Title = title, Episode = episode, Placement = placement };
    }

    /// <summary>
    /// "Prijať návrhy" (owner, 21. 11. 2026 – one button instead of Prijať návrhy názvov and Prijať všetko v skupine): the
    /// language suggestions of a group become its decisions – of the group's tracks and of each file's own tracks without a
    /// language; a doubtful suggestion (to be confirmed at the track) and a language chosen already stay. How many were
    /// accepted.
    /// </summary>
    public static int AcceptLanguageSuggestions(BatchGroup group) => AcceptLanguageSuggestions(group, doubtful: false);

    /// <summary>The language suggestions of a group become its decisions; <paramref name="doubtful"/>: those with a warning too (Prijímam).</summary>
    public static int AcceptLanguageSuggestions(BatchGroup group, bool doubtful)
    {
        var accepted = 0;
        foreach (var (key, track) in SlotKey.Of(group.Representative))
        {
            if (!group.Decisions.Languages.ContainsKey(key) &&
                Evidence(track, key, group) is { Confidence: Confidence.Medium } suggestion && (doubtful || !suggestion.NeedsOwnConfirmation))
            {
                group.Decisions.Languages[key] = suggestion.Language;
                accepted++;
            }
        }

        foreach (var file in group.Files)
        {
            foreach (var (key, track) in SlotKey.Of(file).Where(x => x.Key.Type == TrackType.Audio && x.Track.Language.IsUndetermined))
            {
                if (group.FileSuggestion(file.Path, key) is { } heard && (doubtful || !heard.NeedsOwnConfirmation) &&
                    Evidence(track, key, group, file.Path) is { Confidence: Confidence.Medium } own)
                {
                    group.Decisions.SetFileLanguage(file.Path, key, own.Language);
                    accepted++;
                }
            }
        }

        return accepted;
    }

    /// <summary>
    /// "Prijímam" for the tracks and the files (owner, 9. 12. 2026 – the most probable is taken for everything still
    /// open): every language suggestion becomes a decision, also one with a warning; of two or more pictures the largest
    /// stays; a file stopped by what may be overridden – a missing track of the template, the same episode twice (the
    /// second gets a number), an episode TMDB does not know, another series in the folder, an episode among films, no
    /// sound – is processed anyway. Extras stay out and a file of a MEGA batch stays in it. The plan is to be made again
    /// afterwards. How many decisions were taken.
    /// </summary>
    public static int AcceptMostProbable(IReadOnlyList<BatchItem> items)
    {
        var taken = 0;
        foreach (var group in items.Select(i => i.Group).Distinct())
        {
            taken += AcceptLanguageSuggestions(group, doubtful: true);
        }

        foreach (var item in items)
        {
            if (item.Reasons.Any(r => r.Kind == ReviewReasonKind.MultipleVideoTracks) &&
                SlotKey.Videos(item.File).Where(v => !item.Group.Decisions.Removed.Contains(v.Key)).ToList() is { Count: > 1 } videos)
            {
                // the largest picture (more pixels; the first of equal ones) is the film
                var kept = videos.OrderByDescending(v => Pixels(v.Track)).First().Key;
                foreach (var (key, _) in videos.Where(v => v.Key != kept))
                {
                    item.Group.Decisions.Removed.Add(key);
                    taken++;
                }
            }

            if (item.Reasons.Any(r => r.CanBeOverridden && r.Kind != ReviewReasonKind.ExtraFile) && item.Group.Decisions.ProcessAnyway.Add(item.File.Path))
            {
                taken++;
            }
        }

        return taken;

        static long Pixels(MediaTrack track) =>
            track.PixelDimensions?.Split('x') is [var w, var h] && long.TryParse(w, out var width) && long.TryParse(h, out var height) ? width * height : 0;
    }

    /// <summary>
    /// Best evidence for a track language: a decision for this file, a decision for the group (owner, 29. 10. 2026: also
    /// over a wrong language written in the file – "EN" that is Czech), the file itself, the original track name, or a
    /// suggestion waiting for confirmation (this file's own first, then the group's).
    /// </summary>
    /// <param name="path">The file the track belongs to; null for the group as a whole (its first file's tracks).</param>
    public static LanguageEvidence? Evidence(MediaTrack track, SlotKey key, BatchGroup group, string? path = null)
    {
        if (path is not null && group.Decisions.FileLanguage(path, key) is { } chosen)
        {
            return new LanguageEvidence(chosen, Confidence.Confirmed, EvidenceSource.FileDecision);
        }

        if (group.Decisions.Languages.TryGetValue(key, out var decided))
        {
            return new LanguageEvidence(decided, Confidence.Confirmed, EvidenceSource.GroupDecision);
        }

        // the language read from the subtitles' text wins over the one written in the file (often Czech and Slovak mixed up)
        if (group.Detected.TryGetValue(key, out var detected))
        {
            return detected;
        }

        // owner, 9. 12. 2026: a written language the speech surely contradicts (a Czech dub written as "eng") is corrected
        if (track.Type == TrackType.Audio && !track.Language.IsUndetermined &&
            group.SpeechCheck(path ?? group.Representative.Path, key) is { } heard && heard.Primary != track.Language.Primary)
        {
            return new LanguageEvidence(heard, Confidence.High, EvidenceSource.SpeechCheck) { Detail = Languages.Find(track.Language.Primary)?.Name ?? track.Language.Primary };
        }

        if (!track.Language.IsUndetermined)
        {
            return new LanguageEvidence(track.Language, Confidence.High, EvidenceSource.File);
        }

        if (LanguageGuess.FromName(track.Name) is { } named)
        {
            return new LanguageEvidence(named, Confidence.High, EvidenceSource.TrackName);
        }

        if (path is not null && group.FileSuggestion(path, key) is { } own)
        {
            return own;
        }

        return group.Suggestions.TryGetValue(key, out var suggestion) ? suggestion : null;
    }

    /// <summary>
    /// Fills <see cref="BatchGroup.Suggestions"/> (specification 7.3; forced subtitles are recognised by the rules,
    /// <see cref="Rules.ForcedSubtitles"/>); call
    /// again after decisions change, so a decision in one group can suggest languages for another:
    /// undetermined tracks resembling a track with a known language elsewhere in the folder, and subtitles with very
    /// few entries compared with a full track of the same language. Suggestions are never used without confirmation.
    /// </summary>
    public static void Suggest(BatchAnalysis analysis, RuleProfile? profile = null)
    {
        profile ??= RuleProfile.Default;
        var references = new List<(Fingerprint Print, string Language, BatchGroup Group)>();
        foreach (var group in analysis.Groups)
        {
            foreach (var file in group.Files)
            {
                foreach (var (key, track) in SlotKey.Of(file))
                {
                    if (Evidence(track, key, group, file.Path) is { IsUsable: true } known)
                    {
                        references.Add((Fingerprint.Of(track), known.Language.Primary, group));
                    }
                }
            }
        }

        foreach (var group in analysis.Groups)
        {
            // similarity suggestions are recalculated; suggestions from reading subtitle text or hearing the speech are
            // kept (expensive) and are not replaced by a similarity
            foreach (var key in group.Suggestions.Where(s => s.Value.Source == EvidenceSource.Similarity).Select(s => s.Key).ToList())
            {
                group.Suggestions.Remove(key);
            }

            var representative = group.Representative;
            foreach (var (key, track) in SlotKey.Of(representative))
            {
                if (Evidence(track, key, group) is { IsUsable: true } || group.Suggestions.ContainsKey(key))
                {
                    continue;
                }

                var print = Fingerprint.Of(track);
                var candidates = references.Where(r => r.Group != group && r.Print == print).Select(r => r.Language).Distinct().ToList();
                if (candidates.Count == 1)
                {
                    group.Suggestions[key] = new LanguageEvidence(LanguageTag.FromCode(candidates[0]), Confidence.Medium, EvidenceSource.Similarity);
                }
            }

        }
    }

    /// <summary>What makes two tracks "the same kind": type, codec, channels, sampling rate and the name (normalised).</summary>
    private readonly record struct Fingerprint(TrackType Type, string? CodecId, int? Channels, int? Sampling, string Name)
    {
        public static Fingerprint Of(MediaTrack track) =>
            new(track.Type, track.CodecId, track.AudioChannels, track.AudioSamplingFrequency, Words.Normalize(track.Name));
    }
}

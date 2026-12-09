using Universum.Core.Batch;
using Universum.Core.Execution;
using Universum.Core.IO;
using Universum.Core.Library;
using Universum.Core.Library.Tmdb;
using Universum.Core.Media;
using Universum.Core.MkvToolNix;
using Universum.Core.Processes;
using Universum.Core.Rules;
using Universum.Core.Speech;
using Universum.Core.Subtitles;
using Universum.Core.Templates;
using Universum.Core.Text;

namespace Universum.Tests;

public sealed class BatchTests
{
    private static readonly BatchTemplate FilmCzEn = new()
    {
        Name = "Film CZ + EN",
        Slots =
        [
            new TemplateSlot(TrackType.Audio, "cs", TrackRole.Main, Required: true),
            new TemplateSlot(TrackType.Audio, "en", TrackRole.Main, Required: false),
            new TemplateSlot(TrackType.Subtitles, "cs", TrackRole.Forced, Required: false),
            new TemplateSlot(TrackType.Subtitles, "cs", TrackRole.Main, Required: false),
        ],
    };

    [Test]
    public async Task AnalysisGroupsFilesByStructure()
    {
        using var work = await SeriesFolderAsync();
        var analysis = await AnalyzeAsync(work.Path);

        Assert.Equal(5, analysis.FileCount, "files");
        Assert.Equal(3, analysis.Groups.Count, "groups: three episodes, cz-only, en-only");
        var series = analysis.Groups[0];
        Assert.Equal("A", series.Label);
        Assert.Sequence(["Seriál E2.mkv", "Seriál E3.mkv", "Seriál E10.mkv"], series.Files.Select(f => Path.GetFileName(f.Path)), "natural order");
        Assert.True(series.Signature.Contains("A: en, und", StringComparison.Ordinal), series.Signature);
        Assert.Sequence(["Seriál E5.universum-tmp.mkv", "Seriál E6.0a1b2c3d.universum-tmp"], analysis.LeftoverTemporaryFiles.Select(Path.GetFileName)!, "left-over temporary files found, not analysed");
    }

    [Test]
    public async Task AnalysisShowsFilesAsTheyAreRead()
    {
        using var work = await SeriesFolderAsync();
        var found = new List<string>();
        var inspector = new MkvMergeInspector(await TestData.RequireMkvToolNixAsync(), new ProcessRunner());
        var analysis = await BatchAnalyzer.AnalyzeAsync(work.Path, recursive: false, inspector, found: new SyncProgress<MediaFile>(f => { lock (found) { found.Add(f.Path); } }));
        Assert.Equal(analysis.FileCount, found.Count, "every file read is reported at once");
        Assert.Equal(null, BatchAnalyzer.WhyEmpty(work.Path, recursive: false));
    }

    [Test]
    public void EmptyFolderSaysWhy()
    {
        using var work = new Work();
        void Touch(params string[] parts)
        {
            var path = Path.Combine([work.Path, .. parts]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
        }

        Assert.True(BatchAnalyzer.WhyEmpty(work.Path, true)!.Contains("žiadne video súbory", StringComparison.Ordinal), "an empty folder");
        Touch("Film A.wmv");
        Touch("Film B.wmv");
        Assert.True(BatchAnalyzer.WhyEmpty(work.Path, true) is { } unsupported && unsupported.Contains("nevie prečítať: 2 × WMV", StringComparison.Ordinal),
            "formats mkvmerge cannot read: " + BatchAnalyzer.WhyEmpty(work.Path, true));
        Touch("DVD", "VTS_01_1.VOB");
        Assert.True(BatchAnalyzer.WhyEmpty(work.Path, true)!.Contains("súbory DVD (VOB)", StringComparison.Ordinal), "DVD parts: " + BatchAnalyzer.WhyEmpty(work.Path, true));
        Touch("Kamera", "PRIVATE", "AVCHD", "BDMV", "STREAM", "00000.MTS");
        Assert.Sequence(["00000.MTS"], BatchAnalyzer.FindFiles(work.Path, true).Files.Select(Path.GetFileName)!, "camcorder clips are read");
        File.Delete(Path.Combine(work.Path, "Kamera", "PRIVATE", "AVCHD", "BDMV", "STREAM", "00000.MTS"));
        Touch("Disk", "BDMV", "STREAM", "00001.m2ts");
        Assert.True(BatchAnalyzer.WhyEmpty(work.Path, true)!.Contains("kópia disku", StringComparison.Ordinal), "a disc structure is not split into pieces");
        Assert.Equal(0, BatchAnalyzer.FindFiles(work.Path, true).Files.Count, "nothing of the disc is analysed");
        Touch("Sezóna 1", "Epizóda 1.mp4");
        Assert.True(BatchAnalyzer.WhyEmpty(work.Path, false)!.Contains("zaškrtnite „aj podpriečinky“", StringComparison.Ordinal), "only in subfolders");
        Assert.Equal(null, BatchAnalyzer.WhyEmpty(work.Path, true));
        Assert.Sequence(["Epizóda 1.mp4"], BatchAnalyzer.FindFiles(work.Path, true).Files.Select(Path.GetFileName)!, "MP4 is analysed");
        var results = Path.Combine(work.Path, "Sezóna 1");
        Assert.True(BatchAnalyzer.WhyEmpty(work.Path, true, [results])!.Contains("knižnici s výsledkami", StringComparison.Ordinal), "all video among the results");
        Assert.True(BatchAnalyzer.WhyEmpty(results, true, [results])!.StartsWith("Tento priečinok je v knižnici s výsledkami", StringComparison.Ordinal), "the folder is among the results");
        Assert.Equal(null, BatchAnalyzer.WhyEmpty(work.Path, true, [Path.Combine(work.Path, "Sezóna")]));
        Assert.True(BatchAnalyzer.WhyEmpty(Path.Combine(work.Path, "nie je"), true)!.StartsWith("Priečinok neexistuje", StringComparison.Ordinal), "a missing folder");
    }

    [Test]
    public async Task OtherFormatsAreAnalysed()
    {
        using var work = new Work();
        foreach (var name in new[] { "en-cz.mp4", "sk-en.ts", "und.avi", "cz-only.mkv" })
        {
            File.Copy(TestData.Media(name), Path.Combine(work.Path, name));
        }

        File.WriteAllBytes(Path.Combine(work.Path, "poškodený.mp4"), [1, 2, 3]);
        var analysis = await AnalyzeAsync(work.Path);
        Assert.Equal(4, analysis.FileCount, "MKV, MP4, TS and AVI are read: " + string.Join("; ", analysis.Failed.Select(f => f.Path + " " + f.Error)));
        Assert.True(analysis.Failed.Count == 1 && analysis.Failed[0].Path.EndsWith("poškodený.mp4", StringComparison.Ordinal), "a broken file is named");
        var items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, RuleProfile.Default);
        Assert.True(items.Where(i => !i.File.IsMatroska).All(i => i.Status is BatchStatus.Remux or BatchStatus.NeedsReview),
            "other containers are always written as a new MKV: " + string.Join(", ", items.Select(i => $"{Path.GetFileName(i.File.Path)} {i.Status}")));
    }

    [Test]
    public async Task GroupDecisionResolvesUndeterminedTracks()
    {
        using var work = await SeriesFolderAsync();
        var analysis = await AnalyzeAsync(work.Path);
        var series = analysis.Groups[0];

        var items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly);
        var episode = items.First(i => i.Group == series);
        Assert.Equal(BatchStatus.NeedsReview, episode.Status, "forced subtitles without a language");
        Assert.Equal(EvidenceSource.TrackName, episode.Evidence[new SlotKey(TrackType.Audio, 1)].Source, "'CZ Dabing' resolved from the name");
        Assert.Equal(new SlotKey(TrackType.Subtitles, 0), episode.Reasons.Single().Slot, "only the forced subtitles are open");

        series.Decisions.Languages[new SlotKey(TrackType.Subtitles, 0)] = LanguageTag.FromCode("cs");
        items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly);
        Assert.True(items.Where(i => i.Group == series).All(i => i.Status == BatchStatus.Remux), "all three episodes ready");
        Assert.True(items.Single(i => i.File.Path.EndsWith("cz-only.mkv", StringComparison.Ordinal)).Status == BatchStatus.Unchanged, "clean file unchanged");
    }

    [Test]
    public async Task GroupCorrectsLanguagesAndOrder()
    {
        // owner, 29. 10. 2026: a language written in the file can be corrected for the whole group ("EN" that is Czech),
        // and the tracks moved up or down keep that order in every file of the group
        using var work = await SeriesFolderAsync();
        var analysis = await AnalyzeAsync(work.Path);
        var series = analysis.Groups[0];
        series.Decisions.Languages[new SlotKey(TrackType.Subtitles, 0)] = LanguageTag.FromCode("cs");
        series.Decisions.Languages[new SlotKey(TrackType.Audio, 0)] = LanguageTag.FromCode("sk");
        series.Decisions.Order.AddRange([new SlotKey(TrackType.Subtitles, 2), new SlotKey(TrackType.Subtitles, 0)]);
        var items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly).Where(i => i.Group == series).ToList();
        foreach (var item in items)
        {
            Assert.Equal(EvidenceSource.GroupDecision, item.Evidence[new SlotKey(TrackType.Audio, 0)].Source, "the group's choice wins over the file");
            Assert.Equal("cs,sk", string.Join(",", item.Target.Tracks.Where(t => t.Type == TrackType.Audio).Select(t => t.Language.Primary)), "Slovak audio, Czech first");
            Assert.Equal("en,cs,cs", string.Join(",", item.Target.Tracks.Where(t => t.Type == TrackType.Subtitles).Select(t => t.Language.Primary)), "the user's order");
        }
    }

    [Test]
    public async Task TemplateToleratesMissingOptionalTracks()
    {
        using var work = await SeriesFolderAsync();
        var analysis = await AnalyzeAsync(work.Path);
        analysis.Groups[0].Decisions.Languages[new SlotKey(TrackType.Subtitles, 0)] = LanguageTag.FromCode("cs");
        var library = Library(work.Path, analysis);
        var items = BatchPlanner.Plan(analysis, FilmCzEn, library: library);

        var czOnly = items.Single(i => i.File.Path.EndsWith("cz-only.mkv", StringComparison.Ordinal));
        Assert.True(czOnly.Match.IsAcceptable && czOnly.Match.MissingOptional.Count == 2, "no EN audio, no forced: still matches");
        Assert.Equal(BatchStatus.Place, czOnly.Status, "nothing to change, only into the library");

        var english = items.Single(i => i.File.Path.EndsWith("en-only.mkv", StringComparison.Ordinal));
        Assert.Equal(ReviewReasonKind.MissingRequiredSlot, english.Reasons.Single().Kind, "required Czech audio missing");
        english.Group.Decisions.ProcessAnyway.Add(english.File.Path);
        Assert.True(BatchPlanner.Plan(analysis, FilmCzEn, library: library).Single(i => i.File.Path == english.File.Path).NeedsWork, "processed anyway on request");
    }

    [Test]
    public async Task TemplateOrderAndRemovalOfUnlistedTracks()
    {
        using var work = new Work();
        File.Copy(TestData.Media("sk-cz-mixed.mkv"), Path.Combine(work.Path, "mix.mkv"));
        var analysis = await AnalyzeAsync(work.Path);
        var template = new BatchTemplate
        {
            Name = "CZ + EN",
            Slots = [new(TrackType.Audio, "en", TrackRole.Main, false), new(TrackType.Audio, "cs", TrackRole.Main, true), new(TrackType.Subtitles, "cs", TrackRole.Main, false)],
            Unlisted = UnlistedTracks.Remove,
        };
        var item = BatchPlanner.Plan(analysis, template, library: Library(work.Path, analysis)).Single();
        Assert.Sequence(
            ["video", "audio en", "audio cs", "subtitles cs"],
            item.Target.Tracks.Select(t => t.Type == TrackType.Video ? "video" : $"{t.Type.ToString().ToLowerInvariant()} {t.Language.Primary}"),
            "template order, Slovak tracks removed");
        Assert.Equal(2, item.Target.Removed.Count, "removed tracks");
        Assert.True(item.Target.For(item.Target.Tracks[1].TrackId).Flags.Default, "first audio by template is default");

        var results = await RunAsync(work.Path, [item]);
        Assert.Equal(ProcessingStatus.Done, results.Single().Status, string.Join("; ", results.Single().Messages));
        var written = await (await InspectorAsync()).InspectAsync(results.Single().OutputPath!);
        Assert.Equal(4, written.Tracks.Count, "written tracks");
    }

    [Test]
    public async Task SeriesIsGuessedFromTheNames()
    {
        using var work = await SeriesFolderAsync();
        var analysis = await AnalyzeAsync(work.Path);
        var job = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), analysis);

        Assert.Equal(MediaKind.Series, job.Kind, "most files carry an episode number");
        Assert.Equal<TitleInfo?>(null, job.Series, "title only suggested");
        Assert.Equal("Seriál", job.SeriesSuggestion?.Name, "series title from the file names");
        var czOnly = analysis.Groups.SelectMany(g => g.Files).Single(f => f.Path.EndsWith("cz-only.mkv", StringComparison.Ordinal)).Path;
        Assert.Equal((new EpisodeNumber(1, 1), true), job.EpisodeFor(czOnly), "free number suggested in folder order");
        var episode = analysis.Groups[0].Files[0].Path;
        Assert.Equal((new EpisodeNumber(1, 2), false), job.EpisodeFor(episode), "number from the name");

        analysis.Groups[0].Decisions.Languages[new SlotKey(TrackType.Subtitles, 0)] = LanguageTag.FromCode("cs");
        var items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: job);
        Assert.True(items.All(i => i.Reasons.Any(r => r.Kind == ReviewReasonKind.MissingTitle)), "nothing without a confirmed title");

        job.ConfirmSuggestions();
        items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: job);
        Assert.True(items.All(i => i.Reasons.Single() is { Kind: ReviewReasonKind.MissingTitle, Detail: "chýba rok" }), "the folder is \"Name (Year)\": the year is required");

        job.Series = job.Series! with { Year = 2026 };
        items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: job);
        Assert.True(items.All(i => i.Reasons.Count == 0), string.Join("; ", items.SelectMany(i => i.Reasons).Select(r => r.Kind)));
    }

    [Test]
    public void SeriesFolderIsCheckedEpisodeByEpisode()
    {
        // one analysed folder = one series; season folders, specials, files without numbers, a name/folder conflict,
        // the same episode twice and a file of another series
        using var work = new Work();
        var root = Path.Combine(work.Path, "Vymyslený seriál (2024)");
        string P(params string[] parts)
        {
            var path = Path.GetFullPath(Path.Combine([root, .. parts]));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!File.Exists(path))
            {
                File.WriteAllBytes(path, []);
            }

            return path;
        }

        var analysis = Synthetic(root,
            P("Season 1", "Vymysleny.Serial.S01E01.mkv"),
            P("Season 1", "Vymysleny.Serial.S01E02-E03.mkv"),
            P("Season 1", "Vymysleny.Serial.S01E03.v2.mkv"),
            P("Season 2", "prvá.mkv"),
            P("Season 2", "druhá.mkv"),
            P("Season 2", "Vymysleny.Serial.S01E04.mkv"),
            P("Specials", "Vymysleny Serial E01.mkv"),
            P("Season 1", "Iny.Serial.S01E05.mkv"),
            P("Season 3", "07.mkv"),
            P("Season 2", "Extras", "Vymysleny Serial E09.mkv"));
        var output = Path.Combine(work.Path, "OUTPUT");
        var job = LibraryJob.Guess(new LibraryLayout(output), analysis);

        Assert.True(job is { Kind: MediaKind.Series, KindConfirmed: false }, "season folders: a series, to be confirmed");
        Assert.Equal("Vymyslený seriál (2024)", job.SeriesSuggestion?.FolderName, "the folder in library form wins over the file names");
        Assert.Equal((new EpisodeNumber(2, 1), true), job.EpisodeFor(P("Season 2", "druhá.mkv")), "folder order, season of the folder");
        Assert.Equal((new EpisodeNumber(2, 2), true), job.EpisodeFor(P("Season 2", "prvá.mkv")));
        Assert.Equal((new EpisodeNumber(1, 4), true), job.EpisodeFor(P("Season 2", "Vymysleny.Serial.S01E04.mkv")), "name and folder disagree: to confirm");
        Assert.Equal((new EpisodeNumber(0, 1), false), job.EpisodeFor(P("Specials", "Vymysleny Serial E01.mkv")), "specials: season 0");
        Assert.Equal((new EpisodeNumber(3, 7), true), job.EpisodeFor(P("Season 3", "07.mkv")), "a bare number is suggested as the episode");

        job.Series = new TitleInfo(MediaKind.Series, "Vymyslený seriál", 2024);
        var items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: job);
        Assert.True(items.All(i => i.Reasons.Any(r => r is { Kind: ReviewReasonKind.KindNotConfirmed, Detail: "seriál" })), "the kind waits for confirmation");
        job.Kind = MediaKind.Series;
        items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: job);
        ReviewReasonKind[] Kinds(string path) => items.Single(i => Paths.Same(i.File.Path, path)).Reasons
            .Select(r => r.Kind).Where(k => k is not (ReviewReasonKind.NoAudio or ReviewReasonKind.MultipleVideoTracks or ReviewReasonKind.UndeterminedLanguage)).ToArray();
        Assert.Sequence([ReviewReasonKind.MissingEpisode], Kinds(P("Season 2", "Vymysleny.Serial.S01E04.mkv")), "conflict");
        Assert.Sequence([ReviewReasonKind.DuplicateEpisode], Kinds(P("Season 1", "Vymysleny.Serial.S01E02-E03.mkv")), "episode 3 twice");
        Assert.Sequence([ReviewReasonKind.DuplicateEpisode], Kinds(P("Season 1", "Vymysleny.Serial.S01E03.v2.mkv")));
        Assert.Sequence([ReviewReasonKind.OtherSeries], Kinds(P("Season 1", "Iny.Serial.S01E05.mkv")), "another series");
        Assert.Sequence([], Kinds(P("Season 1", "Vymysleny.Serial.S01E01.mkv")));
        Assert.Sequence([ReviewReasonKind.ExtraFile], Kinds(P("Season 2", "Extras", "Vymysleny Serial E09.mkv")), "an extra is no episode");

        // owner, 31. 10. 2026: Doplnok k názvu makes the second file another version of the episode – no longer a duplicate
        var second = P("Season 1", "Vymysleny.Serial.S01E03.v2.mkv");
        items.Single(i => Paths.Same(i.File.Path, second)).Group.Decisions.Additions[second] = "v2";
        items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: job);
        Assert.Sequence([], Kinds(second), "another version");
        Assert.True(Path.GetFileName(items.Single(i => Paths.Same(i.File.Path, second)).PlannedPath)?.StartsWith("Vymyslený seriál S01E03 - v2 ", StringComparison.Ordinal) == true,
            "the addition in the name: " + items.Single(i => Paths.Same(i.File.Path, second)).PlannedPath);
        items.Single(i => Paths.Same(i.File.Path, second)).Group.Decisions.Additions.Remove(second);
        items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: job);
        foreach (var item in items.Where(i => i.PlannedPath is not null))
        {
            var season = Path.GetFileName(Path.GetDirectoryName(item.PlannedPath))!;
            Assert.True(season is "Season 00" or "Season 01" or "Season 02" or "Season 03", "two-digit season folders: " + item.PlannedPath);
        }

        Assert.Equal(
            Path.Combine(output, "TVSHOWS", "Vymyslený seriál (2024)", "Season 00", "Vymyslený seriál S00E01 - SMALL.mkv"),
            items.Single(i => Paths.Same(i.File.Path, P("Specials", "Vymysleny Serial E01.mkv"))).PlannedPath, "Season 00 (no tracks: no languages, quality or codec)");

        // a file in Specials named S01: Season 00 or Season 01 is asked; accepting all suggestions does not answer it
        var question = P("Specials", "Vymysleny.Serial.S01E02.mkv");
        analysis.Groups[0].Files.Add(new MediaFile { Path = question });
        job = LibraryJob.Guess(new LibraryLayout(output), analysis);
        job.Kind = MediaKind.Series;
        job.Series = new TitleInfo(MediaKind.Series, "Vymyslený seriál", 2024);
        job.ConfirmSuggestions();
        items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: job);
        Assert.Sequence([ReviewReasonKind.SeasonQuestion], Kinds(question), "asked, not accepted");
        Assert.True(items.Single(i => Paths.Same(i.File.Path, question)).Reasons.Single(r => r.Kind == ReviewReasonKind.SeasonQuestion).Detail?.Contains("Season 00", StringComparison.Ordinal) == true, "the question names both seasons");
        // owner, 9. 12. 2026: Prijímam answers it by the most probable – the suggestion
        Assert.True(job.AcceptMostProbable([question]) == 1 && job.EpisodeFor(question) == (new EpisodeNumber(0, 2), false), "Prijímam: the suggestion taken");
        var bonus = P("Specials", "Season 1", "Bonus noc.mkv");
        analysis.Groups[0].Files.Add(new MediaFile { Path = bonus });
        job = LibraryJob.Guess(new LibraryLayout(output), analysis);
        job.Kind = MediaKind.Series;
        job.Series = new TitleInfo(MediaKind.Series, "Vymyslený seriál", 2024);
        job.ConfirmSuggestions();
        items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: job);
        Assert.Sequence([ReviewReasonKind.SeasonQuestion], Kinds(bonus), "a file without a number under Specials is asked too");
        Assert.True(job.EpisodeFor(bonus) is ({ Season: 0 }, true), "suggested in Season 00");
        Assert.Equal(2, job.AnswerSpecials(), "answer: specials");
        analysis.Groups[0].Files.RemoveAll(f => Paths.Same(f.Path, bonus));
        Assert.Equal((new EpisodeNumber(0, 2), false), job.EpisodeFor(question));
        analysis.Groups[0].Files.RemoveAll(f => Paths.Same(f.Path, question));

        // TMDB knows four episodes of season 1 and the specials without a count
        job.ConfirmSuggestions();
        job.SeriesOnTmdb = (job.Series, [new TmdbSeason(0, 0), new TmdbSeason(1, 4), new TmdbSeason(2, 1)]);
        analysis.Groups[0].Decisions.ProcessAnyway.Add(P("Season 1", "Vymysleny.Serial.S01E03.v2.mkv"));
        items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: job);
        Assert.Sequence([], Kinds(P("Season 1", "Vymysleny.Serial.S01E03.v2.mkv")), "processed anyway: a second version (K1)");
        Assert.Sequence([ReviewReasonKind.UnknownEpisode], Kinds(P("Season 2", "prvá.mkv")), "S02E02: TMDB has one episode in season 2");
        Assert.Sequence([], Kinds(P("Season 2", "druhá.mkv")));
        Assert.Sequence([], Kinds(P("Specials", "Vymysleny Serial E01.mkv")), "no count: not checked");
        Assert.Sequence([ReviewReasonKind.UnknownEpisode, ReviewReasonKind.OtherSeries], Kinds(P("Season 1", "Iny.Serial.S01E05.mkv")));

        // a further series sent together from Novinky (owner, 29. 10. 2026): its file goes to its own series
        var other = P("Season 1", "Iny.Serial.S01E05.mkv");
        job.SeriesOfFile[other] = new TitleInfo(MediaKind.Series, "Iný seriál", 2021);
        items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: job);
        Assert.Sequence([], Kinds(other), "no other series, no TMDB check of the first series");
        Assert.Equal(Path.Combine(output, "TVSHOWS", "Iný seriál (2021)", "Season 01"), Path.GetDirectoryName(items.Single(i => Paths.Same(i.File.Path, other)).PlannedPath),
            "into its own series");
        Assert.True(items.Where(i => i.PlannedPath is not null && !Paths.Same(i.File.Path, other)).All(i => i.PlannedPath!.Contains("Vymyslený seriál (2024)", StringComparison.Ordinal)),
            "the other files stay in the series of the batch");
        job.SeriesOfFile.Clear();

        job.Series = new TitleInfo(MediaKind.Series, "Iný názov", 2024);
        Assert.True(job.TmdbKnows(new EpisodeNumber(9, 9)), "the seasons belong to the other title");
    }

    [Test]
    public async Task AllInputFoldersAtOnce()
    {
        // owner, 9. 11. 2026: the input folder of the main disk empty, a series in the input folder of the other disk – the
        // analysis of all input folders finds it, named and numbered as in its own folder (all names invented)
        using var work = new Work();
        var first = Path.Combine(work.Path, "E", "ZDROJ");
        var second = Path.Combine(work.Path, "D", "ZDROJ");
        Directory.CreateDirectory(Path.Combine(first, "MOVIES"));
        Directory.CreateDirectory(Path.Combine(first, "TVSHOWS"));
        string P(string root, params string[] parts)
        {
            var path = Path.GetFullPath(Path.Combine([root, .. parts]));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(TestData.Media("en-only-cz-subs.mkv"), path, overwrite: true);
            return path;
        }

        var episodes = new[] { P(second, "TVSHOWS", "Vymyslený seriál (2024)", "Vymysleny Serial 01.mkv"), P(second, "TVSHOWS", "Vymyslený seriál (2024)", "Vymysleny Serial 02.mkv") };
        var film = P(first, "MOVIES", "Vymyslený film (2020)", "Vymysleny film.mkv");
        var inspector = await InspectorAsync();
        var onlyFirst = await BatchAnalyzer.AnalyzeAsync(Path.Combine(first, "TVSHOWS"), recursive: true, inspector);
        Assert.Equal(0, onlyFirst.FileCount, "the empty folder alone finds nothing (as the owner saw)");
        var analysis = await BatchAnalyzer.AnalyzeAsync(first, recursive: true, inspector, alsoFolders: [second]);
        Assert.True(analysis.FileCount == 3 && analysis.Folders.Count == 2, $"all input folders: the series of the other one found ({analysis.FileCount})");

        var job = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "E", "VYSTUP")), analysis);
        Assert.True(job.Mixed && job.KindFor(episodes[0]) == MediaKind.Series && job.KindFor(film) == MediaKind.Movie, "each file of its own folder kind");
        Assert.Equal("Vymyslený seriál (2024)", job.SuggestedTitleFor(episodes[1])?.FolderName, "the series named by its folder on the other disk");
        Assert.Equal((new EpisodeNumber(1, 2), true), job.EpisodeFor(episodes[1]), "numbered below its own input folder");
        Assert.True(Paths.Same(job.RootOf(episodes[0])!, second) && Paths.Same(job.RootOf(film)!, first), "each file belongs to the input folder it lies in");
    }

    [Test]
    public void FilesAddedToABatchOfTitles()
    {
        // owner, 21. 11. 2026: Do Hromadného – new files join the batch; what was decided for its files stays (all names invented)
        using var work = new Work();
        var root = Path.Combine(work.Path, "Vstup");
        string P(params string[] parts)
        {
            var path = Path.GetFullPath(Path.Combine([root, .. parts]));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
            return path;
        }

        var film = P("MOVIES", "Vymyslený film (2020)", "Vymysleny film.mkv");
        var episode = P("TVSHOWS", "Vymyslený seriál (2024)", "Vymysleny serial S01E01.mkv");
        var analysis = Synthetic(root, film, episode);
        var output = Path.Combine(work.Path, "OUTPUT");
        var job = LibraryJob.Guess(new LibraryLayout(output), analysis);
        job.Movies[film] = new TitleInfo(MediaKind.Movie, "Potvrdený film", 2020);
        analysis.Groups[0].Decisions.Languages[new SlotKey(TrackType.Audio, 0)] = LanguageTag.FromCode("cs");

        var newFilm = P("MOVIES", "Nový film (2025)", "Novy film.mkv");
        var newEpisode = P("TVSHOWS", "Vymyslený seriál (2024)", "Vymysleny serial S01E02.mkv");
        var loose = P("Volny film 2023.mkv");
        var part = Synthetic(root, newFilm, newEpisode, loose);
        Assert.True(!LibraryJob.Guess(new LibraryLayout(output), Synthetic(root, loose)).Mixed, "a loose file alone is one title");
        var guess = LibraryJob.Guess(new LibraryLayout(output), part, alwaysSplit: true);
        Assert.True(guess.Mixed && LibraryJob.Guess(new LibraryLayout(output), Synthetic(root, loose), alwaysSplit: true).Mixed, "added files are split into titles");
        job.Add(guess);
        var joined = analysis.Joined(part.SplitBy(guess.UnitOf));

        Assert.Equal("Potvrdený film", job.Movies[film].Name, "the title decided before stays");
        Assert.True(job.KindFor(newFilm) == MediaKind.Movie && job.KindFor(newEpisode) == MediaKind.Series && job.KindFor(episode) == MediaKind.Series,
            "each file of its own kind");
        Assert.Equal("Vymyslený seriál (2024)", job.SuggestedTitleFor(newEpisode)?.FolderName, "the series named by its folder");
        Assert.True(job.Unsorted.Contains(loose) && !job.Unsorted.Contains(film), "a file outside MOVIES and TVSHOWS waits to be sorted");
        Assert.True(joined.Groups.Count == 4 && ReferenceEquals(joined.Groups[^1], analysis.Groups[0]) && joined.Groups.Take(3).All(g => g.Files.All(f => f.Path != film)),
            $"the new groups first, the group of the batch last ({joined.Groups.Count})");
        Assert.Equal("cs", joined.Groups[^1].Decisions.Languages[new SlotKey(TrackType.Audio, 0)].Primary, "its decisions stay");
        Assert.Equal(joined.Groups.Count, joined.Groups.Select(g => g.Label).Distinct().Count(), "every group has its own letter");
        Assert.Equal(5, joined.FileCount);
    }

    [Test]
    public void FilmsOfACollectionFolderAreTitlesOfTheirOwn()
    {
        // owner, 21. 11. 2026: seven films in one folder below MOVIES were one film with seven versions – the title written
        // for one named all of them; versions of one film stay together (all names invented)
        Assert.Equal(new NameGuess("Vymyslená zbierka - Malé tanečnice", 2006, null), TitleGuess.FromName("Vymyslená zbierka - Malé tanečnice (r.2006)", MediaKind.Movie));
        Assert.Equal(new NameGuess("Vymyslený film", 2008, null), TitleGuess.FromName("Vymyslený film (rok 2008)", MediaKind.Movie));
        Assert.True(TitleGuess.SameFilm("Vymysleny.Film.2020.1080p.WEB-DL", "Vymysleny Film (2020) 720p") && TitleGuess.SameFilm("Hranicny film 1", "Hranicny film 2") &&
                    TitleGuess.SameFilm("Vymyslený film", "Vymyslený film Directors Cut"), "versions of one film");
        Assert.True(!TitleGuess.SameFilm("Zbierka - Malé tanečnice (r.2006)", "Zbierka - Pohádková říše (r.2008)") &&
                    !TitleGuess.SameFilm("Zbierka - Malé tanečnice", "Zbierka - Pohádková říše") && !TitleGuess.SameFilm("Vymyslený film (1990)", "Vymyslený film (2019)"),
            "different films: other words or other years");

        using var work = new Work();
        var root = Path.Combine(work.Path, "Vstup");
        string P(params string[] parts)
        {
            var path = Path.GetFullPath(Path.Combine([root, .. parts]));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
            return path;
        }

        var collection = new[]
        {
            P("MOVIES", "Vymyslená zbierka", "Zbierka - Malé tanečnice (r.2006).avi"), P("MOVIES", "Vymyslená zbierka", "Zbierka - Pohádková říše (r.2008).avi"),
            P("MOVIES", "Vymyslená zbierka", "Zbierka - Sladkých šestnáct (r.2007).avi"),
        };
        var versions = new[] { P("MOVIES", "Iný film (2015)", "Iny.Film.2015.1080p.mkv"), P("MOVIES", "Iný film (2015)", "Iny.Film.2015.720p.mkv") };
        var job = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), Synthetic(root, [.. collection, .. versions]));
        Assert.Equal(4, job.Units!.Count, "three films of the collection, one film with two versions");
        Assert.Equal(3, collection.Select(job.UnitOf).Distinct().Count(), "each film of the collection its own title");
        Assert.Equal(job.UnitOf(versions[0]), job.UnitOf(versions[1]), "the versions together");
        Assert.Equal("Zbierka - Pohádková říše (2008)", job.SuggestedTitleFor(collection[1])?.FolderName, "named by its own file");
        Assert.True(collection.All(f => job.KindFor(f) == MediaKind.Movie && job.KindConfirmedFor(f)), "films for certain – they lie in MOVIES");
        Assert.True(job.TitleKeyOf(collection[0]) != job.TitleKeyOf(collection[1]) && job.TitleKeyOf(versions[0]) == job.TitleKeyOf(versions[1]),
            "one title for the versions, one for each film");

        // a collection in a folder with a year: the folder names none of its films
        var dated = new[] { P("MOVIES", "Zbierka (2006)", "Prvy pribeh.mkv"), P("MOVIES", "Zbierka (2006)", "Druhy pribeh.mkv") };
        var datedJob = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), Synthetic(root, dated));
        Assert.Equal("Prvy pribeh|Druhy pribeh", string.Join("|", dated.Select(f => datedJob.SuggestedTitleFor(f)?.Name)), "each film named by its file");
    }

    [Test]
    public void VariantsOfATitleShareTheirTracks()
    {
        // owner, 21. 11. 2026: one series in three groups – the same tracks shown once, with how many files carry them
        MediaFile File(string path, params (TrackType Type, string Language, bool Forced)[] tracks) => new()
        {
            Path = path,
            Tracks = [new MediaTrack { Id = 0, Type = TrackType.Video }, .. tracks.Select((t, i) => new MediaTrack
            {
                Id = i + 1, Type = t.Type, Language = t.Language == "und" ? LanguageTag.Undetermined : LanguageTag.FromCode(t.Language), Flags = new TrackFlags(Forced: t.Forced),
            })],
        };
        BatchGroup Group(int index, int count, params (TrackType, string, bool)[] tracks)
        {
            var group = new BatchGroup("x" + index, index);
            group.Files.AddRange(Enumerable.Range(0, count).Select(i => File($"/s/{index}/{i}.mkv", tracks)));
            return group;
        }

        const TrackType A = TrackType.Audio, S = TrackType.Subtitles;
        var main = Group(0, 20, (A, "cs", false), (A, "sk", false), (A, "en", false), (S, "cs", true), (S, "cs", false));
        var more = Group(1, 20, (A, "cs", false), (A, "sk", false), (A, "en", false), (S, "cs", true), (S, "cs", false), (S, "en", false));
        var odd = Group(2, 2, (A, "cs", false), (A, "und", false), (A, "en", false), (S, "cs", true), (S, "cs", false));
        var other = Group(3, 5, (A, "en", false));
        var titles = BatchTitles.Of([main, more, odd, other], g => g == other ? null : "S|serial");
        Assert.Equal(2, titles.Count, "the three groups of the series are one title");
        var title = titles[0];
        Assert.True(title.HasVariants && title.Main == main && title.FileCount == 42, "the main variant has the most files");

        var slots = BatchTitles.Slots(title);
        string Of(TitleSlot s) => $"{s.Key}:{s.Track.Language.Primary}{(s.Track.Flags.Forced ? "F" : "")}={s.FileCount}";
        Assert.Equal("Video 1:und=42, Audio 1:cs=42, Audio 2:sk=40, Audio 3:en=42, Subtitles 1:csF=42, Subtitles 2:cs=42, Subtitles 3:en=20, Audio 2:und=2",
            string.Join(", ", slots.Select(Of)), "the picture first; the same track once; English subtitles only in one variant; a sound without a language is never paired");
        Assert.True(slots.Single(s => s.Track.Language.IsUndetermined && s.Key.Type == TrackType.Audio).Group == odd && slots[3].Places.Any(p => p.Group == odd && p.Key == new SlotKey(TrackType.Audio, 2)),
            "the English sound of the odd variant is its third");
    }

    [Test]
    public void FolderSortedIntoMoviesAndShowsIsSplit()
    {
        // owner, 29. 10. 2026: the user sorts films into MOVIES and series into TVSHOWS (each series in its own folder,
        // numbered without S01E01: "Name 1", "Name 01", "KM01"); versions of a film stay a film (all names invented)
        using var work = new Work();
        var root = Path.Combine(work.Path, "Vstup");
        string P(params string[] parts)
        {
            var path = Path.GetFullPath(Path.Combine([root, .. parts]));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
            return path;
        }

        var river = new[] { P("TVSHOWS", "Vymyslená rieka (2021)", "Vymyslená rieka 1.mp4"), P("TVSHOWS", "Vymyslená rieka (2021)", "Vymyslená rieka 2.mp4"),
            P("TVSHOWS", "Vymyslená rieka (2021)", "Vymyslená rieka 10.mp4") };
        var cross = new[] { P("tvshows", "Krížová cesta", "Krížová cesta 01.avi"), P("tvshows", "Krížová cesta", "Krížová cesta 02.avi"),
            P("tvshows", "Krížová cesta", "Krížová cesta 12.avi") };
        var code = new[] { P("TVSHOWS", "Kódové meno (2019)", "KM01.mkv"), P("TVSHOWS", "Kódové meno (2019)", "KM02.mkv"), P("TVSHOWS", "Kódové meno (2019)", "KM10.mkv") };
        var loose = new[] { P("TVSHOWS", "Vymysleny Zradca (2024) S01E05.mkv"), P("TVSHOWS", "Vymysleny Zradca (2024) S01E06.mkv") };
        var versions = new[] { P("MOVIES", "Hraničný film (2018)", "Hranicny film 1.mkv"), P("MOVIES", "Hraničný film (2018)", "Hranicny film 2.mkv"),
            P("MOVIES", "Hraničný film (2018)", "Hranicny film 3.mkv") };
        var found = P("MOVIES", "Najdeny film (2019).mkv");
        var unsorted = P("Nezaradeny 01.mkv");
        var analysis = Synthetic(root, [.. river, .. cross, .. code, .. loose, .. versions, found, unsorted]);

        Assert.Sequence([1, 2, 10], TitleUnits.Sequence(river).Values.Order(), "Name 1, 2, 10");
        Assert.Sequence([1, 2, 10], TitleUnits.Sequence(code).Values.Order(), "KM01, KM02, KM10");
        Assert.Equal(0, TitleUnits.Sequence([P("x", "Abc.mkv"), P("x", "Abd.mkv")]).Count, "no numbers");

        var output = Path.Combine(work.Path, "OUTPUT");
        var job = LibraryJob.Guess(new LibraryLayout(output), analysis);
        Assert.True(job.Mixed && job.Units!.Count == 7, $"seven titles ({job.Units?.Count})");
        string Kinds(params string[] paths) => string.Join(",", paths.Select(p => job.KindFor(p) == MediaKind.Series ? "S" : "F"));
        Assert.Equal("S,S,S,S,S,S,S,S,S,S,S", Kinds([.. river, .. cross, .. code, .. loose]), "everything in TVSHOWS is a series");
        Assert.Equal("F,F,F,F", Kinds([.. versions, found]), "everything in MOVIES is a film – numbered versions too");
        Assert.True(job.KindConfirmedFor(river[0]) && job.KindConfirmedFor(found) && !job.KindConfirmedFor(unsorted) && job.Unsorted.Contains(unsorted),
            "the kind of a sorted file is certain; an unsorted one waits");
        Assert.Equal("Vymyslená rieka (2021)", job.SuggestedTitleFor(river[2])?.FolderName, "the series named by its folder");
        Assert.Equal("Kódové meno (2019)", job.SuggestedTitleFor(code[0])?.FolderName, "also when the files carry only a code");
        Assert.Equal((new EpisodeNumber(1, 10), true), job.EpisodeFor(river[2]), "the number of the sequence, to confirm");
        Assert.Equal((new EpisodeNumber(1, 12), true), job.EpisodeFor(cross[2]));
        Assert.Equal((new EpisodeNumber(1, 10), true), job.EpisodeFor(code[2]));
        Assert.Equal((new EpisodeNumber(1, 6), false), job.EpisodeFor(loose[1]), "S01E06 as written");
        Assert.True(job.UnitOf(loose[0]) == job.UnitOf(loose[1]) && job.SuggestedTitleFor(loose[0])?.Name == "Vymysleny Zradca", "loose episodes of one series together");
        Assert.Equal("Hraničný film (2018)", job.SuggestedTitleFor(versions[2])?.FolderName, "a version named by its film's folder");

        var split = analysis.SplitBy(job.UnitOf);
        Assert.Equal(7, split.Groups.Count, "one group per title");
        Assert.True(split.Groups.All(g => g.Files.Select(f => job.UnitOf(f.Path)).Distinct().Count() == 1), "no group mixes titles");

        var items = BatchPlanner.Plan(split, BatchTemplate.RulesOnly, library: job);
        ReviewReasonKind[] Reasons(string path) => [.. items.Single(i => Paths.Same(i.File.Path, path)).Reasons.Select(r => r.Kind)];
        Assert.True(Reasons(unsorted).Contains(ReviewReasonKind.NotSorted) && !Reasons(river[0]).Contains(ReviewReasonKind.NotSorted), "an unsorted file waits to be sorted");
        Assert.True(items.All(i => !i.Reasons.Any(r => r.Kind == ReviewReasonKind.KindNotConfirmed) || Paths.Same(i.File.Path, unsorted)),
            "the sorted kinds need no confirmation");

        // owner, 9. 12. 2026: Prehľad – the most probable title of a series and kind of an unsorted file (⚠)
        var overview = BatchOverview.Of(items, job);
        Assert.True(overview.Any(e => e is { State: OverviewState.Probable, Topic: OverviewTopic.Title, Detail: "Vymyslená rieka (2021)" } && Paths.Same(e.Item.File.Path, river[2])),
            "the series by its folder, most probable");
        Assert.True(overview.Any(e => e is { State: OverviewState.Probable, Topic: OverviewTopic.NotSorted } && Paths.Same(e.Item.File.Path, unsorted)), "the kind of an unsorted file");

        var riverGroup = split.Groups.First(g => g.Files.Any(f => Paths.Same(f.Path, river[0])));
        job.AcceptAll(riverGroup.Files.Select(f => f.Path).ToList());
        items = BatchPlanner.Plan(split, BatchTemplate.RulesOnly, library: job);
        string? Planned(string path) => items.Single(i => Paths.Same(i.File.Path, path)).PlannedPath;
        Assert.Equal(Path.Combine(output, "TVSHOWS", "Vymyslená rieka (2021)", "Season 01"), Path.GetDirectoryName(Planned(river[2])), "a group accepted: into its series");
        Assert.True(Planned(code[0]) is null && Reasons(code[0]).Contains(ReviewReasonKind.MissingTitle), "the other titles still wait");

        job.ConfirmSuggestions();
        items = BatchPlanner.Plan(split, BatchTemplate.RulesOnly, library: job);
        Assert.True(Path.GetFileName(Planned(code[2]))?.StartsWith("Kódové meno S01E10", StringComparison.Ordinal) == true,
            "named by the series and the number: " + Planned(code[2]) + " | " + string.Join(", ", Reasons(code[2])));
        Assert.True(Planned(found)?.StartsWith(Path.Combine(output, "MOVIES", "Najdeny film (2019)"), StringComparison.Ordinal) == true,
            "a film into the films: " + Planned(found) + " | " + string.Join(", ", Reasons(found)));
        Assert.True(Planned(loose[0])?.StartsWith(Path.Combine(output, "TVSHOWS", "Vymysleny Zradca (2024)", "Season 01"), StringComparison.Ordinal) == true,
            "loose episodes into their series: " + Planned(loose[0]) + " | " + string.Join(", ", Reasons(loose[0])));
        Assert.True(Reasons(cross[0]).Contains(ReviewReasonKind.MissingTitle), "a series without a year waits for it (TMDB or typed)");
        Assert.True(versions.All(v => Planned(v)?.StartsWith(Path.Combine(output, "MOVIES", "Hraničný film (2018)"), StringComparison.Ordinal) == true),
            "the versions of a film into one film");
        Assert.True(items.All(i => i.Reasons.All(r => r.Kind is not (ReviewReasonKind.OtherSeries or ReviewReasonKind.EpisodeAmongFilms))),
            "the titles do not disturb each other – " + string.Join("; ", items.SelectMany(i => i.Reasons).Select(r => r.Kind).Distinct()));

        // owner, 9. 12. 2026: Prijímam takes the most probable kind of a file outside MOVIES and TVSHOWS too
        job.AcceptMostProbable([unsorted]);
        items = BatchPlanner.Plan(split, BatchTemplate.RulesOnly, library: job);
        Assert.True(!job.Unsorted.Contains(unsorted) && job.KindConfirmedFor(unsorted) &&
                    Reasons(unsorted).All(r => r is not (ReviewReasonKind.NotSorted or ReviewReasonKind.KindNotConfirmed)),
            "sorted by the most probable kind – " + string.Join(", ", Reasons(unsorted)));

        // without MOVIES and TVSHOWS the folder is one title, as before
        var classic = Synthetic(root, P("Season 1", "a.mkv"), P("Season 2", "b.mkv"));
        Assert.True(!LibraryJob.Guess(new LibraryLayout(output), classic).Mixed, "season folders: one series");
        Assert.True(!LibraryJob.Guess(new LibraryLayout(output), Synthetic(Path.Combine(root, "tvshows", "Krížová cesta"), cross)).Mixed,
            "a series folder below TVSHOWS analysed on its own: one series");
    }

    [Test]
    public void PrijimamTakesTheMostProbable()
    {
        static MediaTrack Video(int id, string size) => new() { Id = id, Number = id + 1, Type = TrackType.Video, CodecId = "V_MPEG4/ISO/AVC", PixelDimensions = size, Language = LanguageTag.Undetermined };
        static MediaTrack Audio(int id) => new() { Id = id, Number = id + 1, Type = TrackType.Audio, CodecId = "A_AC3", Language = LanguageTag.Undetermined };
        var doubtful = new BatchGroup("A", 0);
        doubtful.Files.Add(new MediaFile { Path = "a.mkv", ContainerType = "Matroska", Tracks = [Video(0, "1920x1080"), Audio(1)] });
        doubtful.Suggestions[new SlotKey(TrackType.Audio, 0)] =
            new LanguageEvidence(LanguageTag.FromCode("cs"), Confidence.Medium, EvidenceSource.Speech) { Detail = "čeština alebo slovenčina – overte", NeedsOwnConfirmation = true };
        var twoFilms = new BatchGroup("B", 1);
        twoFilms.Files.Add(new MediaFile { Path = "b.mkv", ContainerType = "Matroska", Tracks = [Video(0, "720x576"), Video(1, "1920x1080"), Audio(2) with { Language = LanguageTag.FromCode("cs") }] });
        var silent = new BatchGroup("C", 2);
        silent.Files.Add(new MediaFile { Path = "c.mkv", ContainerType = "Matroska", Tracks = [Video(0, "1920x1080")] });
        var analysis = new BatchAnalysis("/", false, [doubtful, twoFilms, silent], [], []);

        var items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly);
        Assert.Equal("UndeterminedLanguage|MultipleVideoTracks|NoAudio", string.Join("|", items.Select(i => string.Join("+", i.Reasons.Select(r => r.Kind)))), "all three wait");
        Assert.Equal(0, BatchPlanner.AcceptLanguageSuggestions(doubtful), "Prijať návrhy leaves a doubtful one");

        Assert.Equal(3, BatchPlanner.AcceptMostProbable(items), "a language, a picture, a file without sound");
        items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly);
        Assert.True(items.All(i => i.Reasons.Count == 0), "nothing waits: " + string.Join("; ", items.SelectMany(i => i.Reasons).Select(r => r.Kind)));
        Assert.Equal("cs", items[0].Target.Tracks.Single(t => t.Type == TrackType.Audio).Language.Primary, "the doubtful suggestion taken");
        Assert.True(items[1].Target.Tracks.Single(t => t.Type == TrackType.Video).TrackId == 1, "the larger picture stays");
        Assert.True(items[2].Status != BatchStatus.NeedsReview, "a file without sound is processed as it is");
    }

    [Test]
    public void PrehladSaysWhatIsSureProbableAndWaiting()
    {
        static MediaTrack Video(int id, string size) => new() { Id = id, Number = id + 1, Type = TrackType.Video, CodecId = "V_MPEG4/ISO/AVC", PixelDimensions = size, Language = LanguageTag.Undetermined };
        static MediaTrack Audio(int id, string language = "und") => new() { Id = id, Number = id + 1, Type = TrackType.Audio, CodecId = "A_AC3", Language = LanguageTag.FromCode(language) };
        static MediaTrack Text(int id) => new() { Id = id, Number = id + 1, Type = TrackType.Subtitles, CodecId = "S_TEXT/UTF8", Language = LanguageTag.Undetermined };
        static BatchGroup Group(string name, int index, params MediaTrack[] tracks)
        {
            var group = new BatchGroup(name, index);
            group.Files.Add(new MediaFile { Path = name + ".mkv", ContainerType = "Matroska", Tracks = tracks });
            return group;
        }

        var audio = new SlotKey(TrackType.Audio, 0);
        var heard = Group("heard", 0, Video(0, "1920x1080"), Audio(1), Text(2));
        heard.SuggestForFile("heard.mkv", audio, new LanguageEvidence(LanguageTag.FromCode("cs"), Confidence.High, EvidenceSource.Speech) { HeardAt = TimeSpan.FromMinutes(12) });
        var probable = Group("probable", 1, Video(0, "1920x1080"), Audio(1));
        probable.Suggestions[audio] = new LanguageEvidence(LanguageTag.FromCode("en"), Confidence.Medium, EvidenceSource.Speech);
        var pictures = Group("pictures", 2, Video(0, "720x576"), Video(1, "1920x1080"), Audio(2, "cs"));
        var silent = Group("silent", 3, Video(0, "1920x1080"));
        var named = Group("named", 4, Video(0, "1920x1080"), Audio(1, "cs"));
        var items = BatchPlanner.Plan(new BatchAnalysis("/", false, [heard, probable, pictures, silent, named], [], []), BatchTemplate.RulesOnly);

        var overview = BatchOverview.Of(items, library: null);
        string Of(string file) => string.Join(", ", overview.Where(e => e.Item.File.Path == file + ".mkv").Select(e => $"{e.State} {e.Topic}{(e.Slot is { } s ? " " + s : "")}"));
        Assert.Equal("Sure Language Audio 1, Waiting LanguageUnknown Subtitles 1", Of("heard"), "the speech heard surely; subtitles nothing tells");
        Assert.True(overview.First(e => e.Item.File.Path == "heard.mkv").Evidence?.HeardAt == TimeSpan.FromMinutes(12), "where it was heard (▶)");
        Assert.Equal("Probable Language Audio 1", Of("probable"), "the most probable");
        Assert.Equal("Probable Pictures Video 2", Of("pictures"), "the larger picture stays");
        Assert.Equal("1920x1080", overview.Single(e => e.Topic == OverviewTopic.Pictures).Detail);
        Assert.Equal("Probable NoAudio", Of("silent"));
        Assert.Equal("", Of("named"), "what the file says itself is not listed");
        Assert.True(BatchOverview.Waiting(overview) is [{ File.Path: "heard.mkv" }], "only the file with nothing to choose waits");
    }

    [Test]
    public void FilmsAndEpisodesAreToldApart()
    {
        using var work = new Work();
        string F(string folder, string name)
        {
            var path = Path.Combine(work.Path, folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
            return path;
        }

        // "Name - Díl N (Year)" with the same year: episodes too
        var parts = Synthetic(Path.Combine(work.Path, "c"), F("c", "Kriminálka Anděl - Díl 1 (2008).mkv"), F("c", "Kriminálka Anděl - Díl 2 (2008).mkv"), F("c", "Kriminálka Anděl - Díl 3 (2008).mkv"));
        Assert.Equal(MediaKind.Series, LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), parts).Kind, "numbered parts of one year");
        var saga = Synthetic(Path.Combine(work.Path, "d"), F("d", "Sága - Časť 1 (2010).mkv"), F("d", "Sága - Časť 2 (2011).mkv"));
        Assert.Equal(MediaKind.Movie, LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), saga).Kind, "parts of different years: films");

        // "Name (Year) Díl N" is a series
        var series = Synthetic(Path.Combine(work.Path, "a"), F("a", "Kriminálka Anděl (2008) Díl 1.mkv"), F("a", "Kriminálka Anděl (2008) Díl 2.mkv"));
        var job = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), series);
        Assert.True(job is { Kind: MediaKind.Series, SeriesSuggestion.FolderName: "Kriminálka Anděl (2008)" }, "a series with its year");

        // films with numbers in their titles stay films; episodes among them and different films under one title go for review
        var films = Synthetic(Path.Combine(work.Path, "b"),
            F("b", "Sága - Časť 2 (2011).mkv"), F("b", "Rally 4x10 (2015).mkv"), F("b", "Okno (2014).mkv"), F("b", "Nine Puzzles S01E01.mkv"));
        job = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), films);
        Assert.Equal(MediaKind.Movie, job.Kind);
        job.ConfirmSuggestions();
        foreach (var (path, title) in job.Movies.ToList())
        {
            job.Movies[path] = title with { Year = title.Year ?? 2025 };
        }

        ReviewReasonKind[] Kinds(IReadOnlyList<BatchItem> items, string name) => items.Single(i => Path.GetFileName(i.File.Path) == name).Reasons
            .Select(r => r.Kind).Where(k => k is not (ReviewReasonKind.NoAudio or ReviewReasonKind.MultipleVideoTracks or ReviewReasonKind.UndeterminedLanguage)).ToArray();
        var planned = BatchPlanner.Plan(films, BatchTemplate.RulesOnly, library: job);
        Assert.Equal("Sága - Časť 2 (2011)", planned.Single(i => i.File.Path.EndsWith("Sága - Časť 2 (2011).mkv", StringComparison.Ordinal)).Title?.FolderName);
        Assert.Sequence([], Kinds(planned, "Rally 4x10 (2015).mkv"), "a film");
        Assert.Sequence([ReviewReasonKind.EpisodeAmongFilms], Kinds(planned, "Nine Puzzles S01E01.mkv"), "an episode among films");

        foreach (var path in job.Movies.Keys.ToList())
        {
            job.Movies[path] = new TitleInfo(MediaKind.Movie, "Okno", 2014);
        }

        planned = BatchPlanner.Plan(films, BatchTemplate.RulesOnly, library: job);
        Assert.Sequence([], Kinds(planned, "Okno (2014).mkv"), "its own title");
        Assert.Sequence([ReviewReasonKind.OtherSeries], Kinds(planned, "Rally 4x10 (2015).mkv"), "another film is no version of Okno");
    }

    [Test]
    public void FilmTitlesFromNames()
    {
        var analysis = Synthetic("/filmy",
            "/filmy/Creep.2004.1080p.BluRay.x264-GRP.mkv",
            "/filmy/Kantara A Legend Chapter 1 (2025) [tmdbid-1083637]/kantara-uhd.mkv",
            "/filmy/Pelíšky (1999)/pelisky.mkv");
        var job = LibraryJob.Guess(new LibraryLayout("/out"), analysis);

        Assert.Equal(MediaKind.Movie, job.Kind);
        Assert.Equal(new TitleInfo(MediaKind.Movie, "Creep", 2004), job.MovieSuggestions[Path.GetFullPath("/filmy/Creep.2004.1080p.BluRay.x264-GRP.mkv")]);
        Assert.Equal(new TitleInfo(MediaKind.Movie, "Pelíšky", 1999), job.MovieSuggestions[Path.GetFullPath("/filmy/Pelíšky (1999)/pelisky.mkv")], "named by its folder");
        Assert.Equal(
            "Kantara A Legend Chapter 1 (2025) [tmdbid-1083637]",
            job.Movies[Path.GetFullPath("/filmy/Kantara A Legend Chapter 1 (2025) [tmdbid-1083637]/kantara-uhd.mkv")].FolderName,
            "library name with an ID: confirmed");
    }

    [Test]
    public async Task RunIsAJobOfTheQueue()
    {
        // owner, 29. 10. 2026: Hromadné spracovanie is seen in Fronta úloh and Výstup úloh – a line for every file
        using var work = await SeriesFolderAsync();
        var analysis = await AnalyzeAsync(work.Path);
        analysis.Groups[0].Decisions.Languages[new SlotKey(TrackType.Subtitles, 0)] = LanguageTag.FromCode("cs");
        var library = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), analysis);
        library.ConfirmSuggestions();
        library.Series = new TitleInfo(MediaKind.Series, "Seriál", 2026);
        var items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library);
        var processor = new FileProcessor(await TestData.RequireMkvToolNixAsync(), new ProcessRunner(), new NoRecycleBin(), Path.Combine(work.Path, "_journal"));
        var queue = new Universum.Core.Jobs.JobQueue();

        // a run still waiting is taken out of the queue: it ends as cancelled, nothing is written
        var waiting = new Universum.Core.Jobs.BatchJob("čaká", items, processor, new OutputOptions(OriginalHandling.Keep));
        queue.Add(waiting);
        Assert.True(queue.Remove(waiting) && waiting.Status == Universum.Core.Jobs.JobStatus.Cancelled && waiting.Results.Count == 0, "removed before it ran");

        var job = new Universum.Core.Jobs.BatchJob("Hromadné spracovanie: test", items, processor, new OutputOptions(OriginalHandling.Keep));
        queue.Add(job);
        await queue.Start();

        Assert.Equal(Universum.Core.Jobs.JobStatus.Done, job.Status, string.Join(" | ", job.Messages.Select(m => m.Text)));
        Assert.Equal(5, job.FileCount, "five files to write");
        Assert.Equal(6, job.Messages.Count, "the start and a line per file: " + string.Join(" | ", job.Messages.Select(m => m.Text)));
        Assert.True(job.Messages.Skip(1).All(m => m.Text.Contains(" / 5 · OK: ", StringComparison.Ordinal) && m.Text.Contains("Season 01", StringComparison.Ordinal)),
            "each file with its place in the library");
        Assert.Equal("5 z 5 súborov v knižnici.", job.Outcome, "outcome in the queue");
        Assert.Equal(1.0, job.Progress, "progress");
        Assert.True(!queue.Retry(job), "a finished run is not repeated from the queue (the page analyses again)");
    }

    [Test]
    public async Task StudioEditsGoIntoTheBatchAndMega()
    {
        // owner, 30. 10. 2026: Upraviť v štúdiu → Uložiť do úlohy – new times, a track left out, a subtitle file added
        using var work = new Work();
        var film = Path.Combine(work.Path, "Vymysleny Studiovy Film (2026).mkv");
        File.Copy(TestData.Media("en-only-cz-subs.mkv"), film);
        var added = Path.Combine(work.Path, "pridane v studiu.srt");
        await File.WriteAllTextAsync(added, "1\r\n00:00:00,500 --> 00:00:01,000\r\nPridaný titulok.\r\n");
        var analysis = await AnalyzeAsync(work.Path);
        var group = analysis.Groups.Single();
        Assert.True(group.Files.Single().Tracks.All(t => t.ExternalFile is null), "the analysis does not take the file (another name)");
        group.Decisions.Studio[group.Files.Single().Path] = new StudioEdits
        {
            Timings = { [3] = SubtitleTiming.Delay(1500) },
            FileTimings = { [added] = SubtitleTiming.Delay(-200) },
            Removed = [2],
            Added = [new StudioFile(added, LanguageTag.FromCode("cs"), true, false, "S_TEXT/UTF8", "SubRip/SRT", true, 1)],
            Names = { [3] = "Vlastný názov titulkov" },
            FileNames = { [added] = "Pridané v štúdiu" },
        };
        // owner, 30. 10. 2026: Track name for the whole group (audio) and in the studio (subtitles)
        group.Decisions.Names[new SlotKey(TrackType.Audio, 0)] = "Originálny zvuk";
        var library = Library(work.Path, analysis);
        var item = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library).Single();
        var external = item.File.Tracks.SingleOrDefault(t => t.ExternalFile == added);
        Assert.True(external is not null && item.Target.For(3).Timing == SubtitleTiming.Delay(1500) && item.Target.For(external.Id).Timing == SubtitleTiming.Delay(-200) &&
                    item.Target.Removed.Any(t => t.Id == 2) && item.NeedsWork,
            $"the plan: the file added, new times, track 2 left out – {string.Join(", ", item.Target.Tracks.Select(t => $"{t.TrackId}:{t.Timing?.MkvMergeValue}"))}");

        // a MEGA batch keeps them (also to be opened again in Hromadné spracovanie)
        var file = Path.Combine(work.Path, "mega", "mega.json");
        new Universum.Core.Mega.MegaStore(file).Add("Štúdio", library.Layout.Root, RuleProfile.Default, OriginalsMode.Keep, [item]);
        var stored = new Universum.Core.Mega.MegaStore(file).Batches.Single().Files.Single();
        Assert.True(stored.Timings.Count == 2 && stored.Studio is { Added.Count: 1, Removed: [2] } && stored.Externals.Any(e => e.Path == added) &&
                    stored.Decisions().Timings[3] == SubtitleTiming.Delay(1500) && stored.Forced[external!.Id],
            "the MEGA batch holds the times, the edits and the added file – forced, as added");
        Assert.True(item.Target.For(external!.Id) is { Role: TrackRole.Forced }, "the added file is forced subtitles in the plan");
        Assert.True(item.Target.Tracks.First(t => t.Type == TrackType.Audio).Name == "Originálny zvuk" && item.Target.For(3).Name == "Vlastný názov titulkov" &&
                    item.Target.For(external.Id).Name == "Pridané v štúdiu" && stored.Names.Count == 3 && stored.Decisions().Names[3] == "Vlastný názov titulkov",
            "the names written: the group's audio, the studio's subtitles (also over Forced); MEGA keeps them");

        // written: the added file is a track, the English subtitles are left out
        var result = (await RunAsync(work.Path, [item])).Single();
        Assert.Equal(ProcessingStatus.Done, result.Status, string.Join("; ", result.Messages));
        var written = await (await InspectorAsync()).InspectAsync(result.OutputPath!);
        Assert.Equal("cs,cs,cs", string.Join(",", written.TracksOf(TrackType.Subtitles).Select(t => t.Language.Primary)), "Czech, Czech forced and the added Czech file");
        Assert.True(written.TracksOf(TrackType.Audio).First().Name == "Originálny zvuk" && written.TracksOf(TrackType.Subtitles).Any(t => t.Name == "Vlastný názov titulkov") &&
                    written.TracksOf(TrackType.Subtitles).Any(t => t.Name == "Pridané v štúdiu"),
            "the names written into the file – " + string.Join(" | ", written.Tracks.Select(t => t.Name)));
    }

    [Test]
    public async Task PictureEditsGoIntoTheBatchAndMega()
    {
        // owner, 2. 11. 2026: Obraz v štúdiu → Uložiť do úlohy – a cut, the proportions; the picture written anew when turned
        using var work = new Work();
        var film = Path.Combine(work.Path, "Vymysleny Obrazovy Film (2026).mkv");
        File.Copy(TestData.Media("en-only-cz-subs.mkv"), film);
        var analysis = await AnalyzeAsync(work.Path);
        var group = analysis.Groups.Single();
        var parts = new List<Universum.Core.Video.CutPart> { new(TimeSpan.Zero, TimeSpan.FromSeconds(1)) };
        var subtitles = new StudioEdits { Timings = { [3] = SubtitleTiming.Delay(500) } };
        var picture = new StudioEdits { Video = new StudioVideo(parts, parts, ExactCut: false, Universum.Core.Video.VideoRecipe.None, "4/3") };

        // each studio saves its part over the others'
        var both = picture.VideoOver(subtitles);
        Assert.True(both.Timings.Count == 1 && both.Video is { Aspect: "4/3" } && new StudioEdits().SubtitlesOver(both).Video is not null &&
                    new StudioEdits().SoundsOver(both) is { Video: not null, Timings.Count: 1 } && new StudioEdits().VideoOver(both) is { Video: null, Timings.Count: 1 } &&
                    both.Describe().Contains("pomer strán 4:3", StringComparison.Ordinal),
            "the studios' parts kept apart – " + both.Describe());

        group.Decisions.Studio[film] = both;
        var library = Library(work.Path, analysis);
        var item = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library).Single();
        var video = item.Target.Tracks.Single(t => t.Type == TrackType.Video);
        Assert.True(item.Target.Cut is [{ End.TotalSeconds: 1 }] && video.AspectRatio == "4/3" && item.Plan.Method == Universum.Core.Planning.WriteMethod.Remux &&
                    item.File.Tracks.All(t => t.VideoEncode is null),
            "the plan: cut at key frames and the proportions, the picture as it is");

        // turned: the picture written anew in a track of its own, the video's own left out, the proportions turned too
        var turned = new StudioEdits { Video = new StudioVideo(parts, parts, ExactCut: true, new Universum.Core.Video.VideoRecipe(Rotation: 90), "16/9") };
        group.Decisions.Studio[film] = turned;
        var anew = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library).Single();
        var written = anew.File.Tracks.SingleOrDefault(t => t.VideoEncode is not null);
        Assert.True(written is { VideoEncode.Recipe.Rotation: 90, VideoEncode.Keyframes.Count: 2 } && anew.Target.Removed.Any(t => t.Id == 0) &&
                    anew.Target.Tracks.Single(t => t.Type == TrackType.Video) is { AspectRatio: "9/16" } only && only.TrackId == written.Id && anew.Target.Issues.All(i => !i.IsBlocking),
            "turned: one picture, written anew – " + string.Join(" | ", anew.Target.Tracks.Select(t => $"{t.TrackId}:{t.Type}")));

        // MEGA keeps the cut, the proportions and the picture written anew
        var store = Path.Combine(work.Path, "mega", "mega.json");
        new Universum.Core.Mega.MegaStore(store).Add("Obraz", library.Layout.Root, RuleProfile.Default, OriginalsMode.Keep, [anew]);
        var stored = new Universum.Core.Mega.MegaStore(store).Batches.Single().Files.Single();
        Assert.True(stored.Cut is [{ End.TotalSeconds: 1 }] && stored.VideoAspect == "9/16" && stored.Studio?.Video is { ExactCut: true, Recipe.Rotation: 90, Parts.Count: 1 } &&
                    stored.Externals.Any(e => e.ToTrack().VideoEncode is { Recipe.Rotation: 90, Keyframes.Count: 2 }) &&
                    UniversumRules.Apply(item.File with { Tracks = [.. analysis.Groups.Single().Files.Single().Tracks, .. stored.Externals.Select(e => e.ToTrack())] },
                        RuleProfile.Default, stored.Decisions()) is { Cut.Count: 1 } again && again.Tracks.Single(t => t.Type == TrackType.Video).AspectRatio == "9/16",
            "the MEGA batch holds the picture's edits");

        // written: the cut film with the proportions (the first plan – no picture written anew)
        var result = (await RunAsync(work.Path, [item])).Single();
        Assert.Equal(ProcessingStatus.Done, result.Status, string.Join("; ", result.Messages));
        var cut = await (await InspectorAsync()).InspectAsync(result.OutputPath!);
        Assert.True(cut.TracksOf(TrackType.Video).Single().DisplayAspect is { } shown && Math.Abs(shown - (4.0 / 3)) < 0.05,
            "the proportions written – " + cut.TracksOf(TrackType.Video).Single().DisplayDimensions);
    }

    [Test]
    public async Task SoundEditsGoIntoTheBatchAndMega()
    {
        // owner, 30. 10. 2026: Úprava audiostopy → Uložiť do úlohy – a sound of the video written anew, a dub added and moved
        if (Ffmpeg() is not { } ffmpeg)
        {
            Assert.Skip("FFmpeg not on PATH");
            return;
        }

        using var work = new Work();
        var film = Path.Combine(work.Path, "Vymysleny Zvukovy Film (2026).mkv");
        File.Copy(TestData.Media("en-und-cz-forced.mkv"), film);
        var dub = Path.Combine(work.Path, "dabing k filmu.mka");
        var made = await new ProcessRunner().RunAsync(new ProcessRequest(ffmpeg, ["-nostdin", "-v", "error", "-i", film, "-map", "0:a:0", "-c:a", "flac", dub]));
        Assert.True(made.ExitCode == 0, made.StandardError);
        var analysis = await AnalyzeAsync(work.Path);
        var group = analysis.Groups.Single(g => g.Files.Any(f => f.Path == film));
        var dubTrack = (await (await InspectorAsync()).InspectAsync(dub)).TracksOf(TrackType.Audio).Single();
        group.Decisions.Studio[film] = new StudioEdits
        {
            SoundRecipes = { [1] = new Universum.Core.Audio.AudioRecipe(SubtitleTiming.Delay(100), Codec: Universum.Core.Audio.AudioCodec.Aac, Stereo: true) },
            SoundNames = { [1] = "Originál" },
            SoundLanguages = { [2] = LanguageTag.FromCode("en") },
            AddedSounds = [new StudioSound(dub, 0, dubTrack with { Id = 1000, ExternalFile = dub, ExternalTrack = dubTrack.Id }, LanguageTag.FromCode("cs"), "Dabing",
                new Universum.Core.Audio.AudioRecipe(SubtitleTiming.Delay(-200)))],
        };
        group.Decisions.Languages[new SlotKey(TrackType.Subtitles, 0)] = LanguageTag.FromCode("cs");
        var library = Library(work.Path, analysis);
        var item = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library).Single(i => i.File.Path == film);
        var anew = item.File.Tracks.SingleOrDefault(t => t.Encode is not null);
        var added = item.File.Tracks.SingleOrDefault(t => t.ExternalFile == dub);
        Assert.True(anew is { CodecId: "A_AAC", AudioChannels: 2 } && added is not null && item.Target.Removed.Any(t => t.Id == 1) &&
                    item.Target.For(anew.Id) is { Name: "Originál", Timing.DelayMilliseconds: 100 } && item.Target.For(added.Id) is { Name: "Dabing", Timing.DelayMilliseconds: -200 } &&
                    item.Target.For(added.Id).Language.Primary == "cs" && item.Target.For(2).Language.Primary == "en",
            "the plan: the English sound written anew in its place, the dub added – " + string.Join(" | ", item.Target.Tracks.Select(t => $"{t.TrackId}:{t.Name}:{t.Timing?.MkvMergeValue}")));
        var audioOrder = item.Target.Tracks.Where(t => t.Type == TrackType.Audio).Select(t => t.TrackId).ToList();
        Assert.True(audioOrder.IndexOf(anew!.Id) < audioOrder.IndexOf(2) && item.Target.For(added!.Id).Flags.Default,
            "the Czech dub first (the rules), then the sound written anew in its original's place before the other English one – " + string.Join(",", audioOrder));

        // MEGA keeps the tracks whole, the sound written anew too
        var store = Path.Combine(work.Path, "mega", "mega.json");
        new Universum.Core.Mega.MegaStore(store).Add("Zvuk", library.Layout.Root, RuleProfile.Default, OriginalsMode.Keep, [item]);
        var stored = new Universum.Core.Mega.MegaStore(store).Batches.Single().Files.Single();
        Assert.True(stored.Externals.Any(e => e.ToTrack().Encode is { Recipe.Stereo: true }) && stored.Externals.Any(e => e.ToTrack() is { Type: TrackType.Audio, ExternalTrack: 0 } t && t.ExternalFile == dub) &&
                    stored.Studio is { AddedSounds.Count: 1, SoundRecipes.Count: 1 }, "the MEGA batch keeps the sounds");

        var result = (await RunAsync(work.Path, [item])).Single();
        Assert.Equal(ProcessingStatus.Done, result.Status, string.Join("; ", result.Messages));
        var written = await (await InspectorAsync()).InspectAsync(result.OutputPath!);
        Assert.True(written.TracksOf(TrackType.Audio).Count() == 3 && written.TracksOf(TrackType.Audio).Any(t => t is { CodecId: "A_AAC", AudioChannels: 2, Name: "Originál" }) &&
                    written.TracksOf(TrackType.Audio).Any(t => t is { CodecId: "A_FLAC", Name: "Dabing" } && t.Language.Primary == "cs"),
            "written: the sound anew, the other one, the dub – " + string.Join(" | ", written.TracksOf(TrackType.Audio).Select(t => $"{t.CodecId} {t.AudioChannels} {t.Name} {t.Language.Primary}")));
    }

    [Test]
    public async Task MegaBatchKeepsItsFilesAndDecisions()
    {
        // owner, 29. 10. 2026: a MEGA batch is the exact list of prepared files with every decision; its files are
        // reserved (Hromadné spracovanie shows them "v dávke N"), files put into the folder later never join it
        using var work = await SeriesFolderAsync();
        var analysis = await AnalyzeAsync(work.Path);
        var series = analysis.Groups[0];
        series.Decisions.Languages[new SlotKey(TrackType.Subtitles, 0)] = LanguageTag.FromCode("cs");
        series.Decisions.Order.AddRange([new SlotKey(TrackType.Subtitles, 2)]);
        var library = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), analysis);
        library.ConfirmSuggestions();
        library.Series = new TitleInfo(MediaKind.Series, "Seriál", 2026);
        var items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library);
        var ready = items.Where(i => i.NeedsWork).ToList();
        Assert.Equal(5, ready.Count, "five prepared files");

        var file = Path.Combine(work.Path, "mega", "mega.json");
        var store = new Universum.Core.Mega.MegaStore(file);
        var batch = store.Add("Test", library.Layout.Root, RuleProfile.Default, OriginalsMode.Keep, ready)!;
        Assert.True(batch is { Number: 1, Label: "Dávka 1", State: Universum.Core.Mega.MegaBatchState.Waiting } && batch.Files.Count == 5, "batch 1 with five files");
        Assert.True(store.Add("Again", library.Layout.Root, RuleProfile.Default, OriginalsMode.Keep, ready) is null, "a file belongs to one open batch only");
        Assert.Equal(5, store.Reserved().Count, "its files are reserved");

        var replanned = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library,
            reserved: store.Reserved().ToDictionary(r => r.Key, r => r.Value.Label, Paths.Comparer));
        Assert.True(replanned.Where(i => ready.Any(r => r.File.Path == i.File.Path))
                .All(i => !i.NeedsWork && i.Reasons.Any(r => r.Kind == ReviewReasonKind.InMegaBatch && r.Detail == "Dávka 1")),
            "Hromadné spracovanie shows them in the batch and does not write them itself");

        // read again from the file: the same files with the same decisions; a batch queued when UNIVERSUM ended waits again
        batch.State = Universum.Core.Mega.MegaBatchState.Queued;
        store.Save();
        var again = new Universum.Core.Mega.MegaStore(file).Batches.Single();
        Assert.Equal(Universum.Core.Mega.MegaBatchState.Waiting, again.State, "an unfinished run waits again");
        var episode = ready.First(i => i.Episode is not null);
        var stored = again.Files.Single(f => f.Path == episode.File.Path);
        Assert.Equal(LibraryIndex.TargetSignature(episode.Target),
            LibraryIndex.TargetSignature(UniversumRules.Apply(episode.File, RuleProfile.Default, stored.Decisions())), "the same target from the stored decisions");
        Assert.True(stored.Title == episode.Title && stored.Episode == episode.Episode && stored.PlannedPath == episode.PlannedPath, "title, episode, place");

        // the time: due when it comes; a time missed while UNIVERSUM was not running waits for the user
        again.Start = Universum.Core.Mega.MegaStart.At;
        again.StartAt = DateTime.Now.AddHours(-2);
        var reloaded = new Universum.Core.Mega.MegaStore(file);
        Assert.Equal(0, reloaded.Due(DateTime.Now).Count, "the stored batch has no time yet");
        var timed = reloaded.Batches[0];
        timed.Start = Universum.Core.Mega.MegaStart.At;
        timed.StartAt = DateTime.Now.AddMinutes(1);
        Assert.Equal(0, reloaded.Due(DateTime.Now).Count, "not yet");
        timed.StartAt = DateTime.Now.AddMinutes(-1);
        Assert.Equal(1, reloaded.Due(DateTime.Now).Count, "its time has come");
        timed.StartAt = DateTime.Now.AddHours(-3);
        Assert.Equal(0, reloaded.Due(DateTime.Now).Count, "missed: UNIVERSUM did not run, the computer slept or the time is in the past");
        Assert.Equal(Universum.Core.Mega.MegaBatchState.Missed, timed.State, "marked as missed – a night run is not started in the morning");
        Assert.Equal(Universum.Core.Mega.MegaBatchState.Missed, new Universum.Core.Mega.MegaStore(file).Batches[0].State, "and kept so");
    }

    [Test]
    public async Task MegaRunChecksEveryFileFirst()
    {
        // owner, 29. 10. 2026: right before the run each file is read again – a changed or missing one is skipped
        using var work = await SeriesFolderAsync();
        var analysis = await AnalyzeAsync(work.Path);
        analysis.Groups[0].Decisions.Languages[new SlotKey(TrackType.Subtitles, 0)] = LanguageTag.FromCode("cs");
        var library = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), analysis);
        library.ConfirmSuggestions();
        library.Series = new TitleInfo(MediaKind.Series, "Seriál", 2026);
        var ready = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library).Where(i => i.NeedsWork).ToList();
        var store = new Universum.Core.Mega.MegaStore(Path.Combine(work.Path, "mega.json"));
        var batch = store.Add("Test", library.Layout.Root, RuleProfile.Default, OriginalsMode.Keep, ready)!;

        var changed = batch.Files.First(f => f.Path.EndsWith("Seriál E3.mkv", StringComparison.Ordinal)).Path;
        File.SetLastWriteTimeUtc(changed, File.GetLastWriteTimeUtc(changed).AddMinutes(1));
        var missing = batch.Files.First(f => f.Path.EndsWith("en-only.mkv", StringComparison.Ordinal)).Path;
        File.Move(missing, missing + ".preč");

        var inspector = await InspectorAsync();
        var processor = new FileProcessor(await TestData.RequireMkvToolNixAsync(), new ProcessRunner(), new NoRecycleBin(), Path.Combine(work.Path, "_journal"));
        var job = new Universum.Core.Mega.MegaJob(batch, processor, (path, token) => inspector.InspectAsync(path, token));
        var queue = new Universum.Core.Jobs.JobQueue();
        queue.Add(job);
        await queue.Start();

        string Messages() => string.Join(" | ", job.Messages.Select(m => m.Text));
        Assert.Equal(Universum.Core.Jobs.JobStatus.DoneWithWarnings, job.Status, Messages());
        var states = batch.Files.ToDictionary(f => Path.GetFileName(f.Path), f => f.State);
        Assert.Equal(Universum.Core.Mega.MegaFileState.Skipped, states["Seriál E3.mkv"], "changed since: skipped – " + Messages());
        Assert.Equal(Universum.Core.Mega.MegaFileState.Skipped, states["en-only.mkv"], "missing: skipped");
        Assert.True(batch.Files.Single(f => f.Path == missing).Note == "súbor chýba", "the reason is kept");
        Assert.Equal(3, states.Values.Count(s => s == Universum.Core.Mega.MegaFileState.Done), "the others are written – " + Messages());
        Assert.True(File.Exists(Path.Combine(library.Layout.Shows, "Seriál (2026)", "Season 01", "Seriál S01E02 - CZ EN SD H264 SMALL.mkv")), "into the library");
        Assert.True(!File.Exists(Path.Combine(library.Layout.Shows, "Seriál (2026)", "Season 01", "Seriál S01E03 - CZ EN SD H264 SMALL.mkv")), "the changed file is not");
        Assert.Equal("3 z 5 súborov v knižnici, 2 preskočených pri kontrole.", job.Outcome, "outcome");
        Assert.True(job.Messages.Count(m => m.Text.StartsWith("PRESKOČENÝ", StringComparison.Ordinal)) == 2, "skipped files in the output");
    }

    [Test]
    public async Task MegaBatchDeletesOriginalsWhenSentSo()
    {
        // owner, 30. 10. 2026: a batch takes over "zmazať automaticky" – each original to the Recycle Bin right after its result
        using var work = await SeriesFolderAsync();
        var analysis = await AnalyzeAsync(work.Path);
        analysis.Groups[0].Decisions.Languages[new SlotKey(TrackType.Subtitles, 0)] = LanguageTag.FromCode("cs");
        var library = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), analysis);
        library.ConfirmSuggestions();
        library.Series = new TitleInfo(MediaKind.Series, "Seriál", 2026);
        var ready = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library).Where(i => i.NeedsWork && i.File.Path.Contains("Sezóna", StringComparison.Ordinal)).ToList();
        var store = new Universum.Core.Mega.MegaStore(Path.Combine(work.Path, "mega.json"));
        var batch = store.Add("Test", library.Layout.Root, RuleProfile.Default, OriginalsMode.DeleteAutomatically, ready)!;
        Assert.Equal(OriginalsMode.DeleteAutomatically, new Universum.Core.Mega.MegaStore(Path.Combine(work.Path, "mega.json")).Batches[0].Originals, "kept with the batch");

        var bin = new RecordingRecycleBin(Path.Combine(work.Path, "bin"));
        var processor = new FileProcessor(await TestData.RequireMkvToolNixAsync(), new ProcessRunner(), bin, Path.Combine(work.Path, "_journal")) { DeleteOriginalsAllowed = true };
        var inspector = await InspectorAsync();
        var queue = new Universum.Core.Jobs.JobQueue();
        var job = new Universum.Core.Mega.MegaJob(batch, processor, (path, token) => inspector.InspectAsync(path, token));
        queue.Add(job);
        await queue.Start();

        Assert.Equal(Universum.Core.Jobs.JobStatus.Done, job.Status, string.Join(" | ", job.Messages.Select(m => m.Text)));
        Assert.True(batch.Files.All(f => f.State == Universum.Core.Mega.MegaFileState.Done && f.OriginalRemoved && !File.Exists(f.Path) && File.Exists(f.ResultPath!)),
            "results in the library, originals in the Recycle Bin");
        Assert.Equal(ready.Count, bin.Recycled.Count, "only the batch's originals");
        Assert.True(job.Messages.Count(m => m.Text.EndsWith("originál v Koši", StringComparison.Ordinal)) == ready.Count, "said in the output");
    }

    [Test]
    public async Task MegaSuperFastMovesHeaderOnlyOriginalsIntoTheLibrary()
    {
        // owner, 2. 11. 2026: Superrýchle – a header-only original becomes its result (Vrátiť originál puts it back), the
        // others are written anew and their originals go to the Recycle Bin
        using var work = await SeriesFolderAsync();
        var analysis = await AnalyzeAsync(work.Path);
        analysis.Groups[0].Decisions.Languages[new SlotKey(TrackType.Subtitles, 0)] = LanguageTag.FromCode("cs");
        var library = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), analysis);
        library.ConfirmSuggestions();
        library.Series = new TitleInfo(MediaKind.Series, "Seriál", 2026);
        var all = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library);
        var ready = all.Where(i => i.NeedsWork && i.Placement is not null).ToList();
        var headerOnly = ready.Count(i => i.Plan.Method != Universum.Core.Planning.WriteMethod.Remux);
        Assert.True(headerOnly > 0 && headerOnly < ready.Count, $"header-only files and others ({headerOnly} of {ready.Count})");
        var store = new Universum.Core.Mega.MegaStore(Path.Combine(work.Path, "mega.json"));
        var batch = store.Add("Test", library.Layout.Root, RuleProfile.Default, OriginalsMode.MoveIntoLibrary, ready)!;
        Assert.Equal(OriginalsMode.MoveIntoLibrary, new Universum.Core.Mega.MegaStore(Path.Combine(work.Path, "mega.json")).Batches[0].Originals, "kept with the batch");

        var bin = new RecordingRecycleBin(Path.Combine(work.Path, "bin"));
        var processor = new FileProcessor(await TestData.RequireMkvToolNixAsync(), new ProcessRunner(), bin, Path.Combine(work.Path, "_journal")) { DeleteOriginalsAllowed = true };
        var inspector = await InspectorAsync();
        var queue = new Universum.Core.Jobs.JobQueue();
        var job = new Universum.Core.Mega.MegaJob(batch, processor, (path, token) => inspector.InspectAsync(path, token));
        queue.Add(job);
        await queue.Start();

        Assert.Equal(Universum.Core.Jobs.JobStatus.Done, job.Status, string.Join(" | ", job.Messages.Select(m => m.Text)));
        var moved = batch.Files.Where(f => f.UndoRecord is not null).ToList();
        Assert.True(batch.Files.All(f => f.State == Universum.Core.Mega.MegaFileState.Done && f.OriginalRemoved && !File.Exists(f.Path) && File.Exists(f.ResultPath!)) &&
                    moved.Count == headerOnly && bin.Recycled.Count == ready.Count - headerOnly &&
                    job.Messages.Count(m => m.Text.EndsWith("originál presunutý do knižnice", StringComparison.Ordinal)) == headerOnly,
            $"moved {moved.Count} of {headerOnly} header-only, {bin.Recycled.Count} in the Recycle Bin – " + string.Join(" | ", job.Messages.Select(m => m.Text)));
        if (moved.FirstOrDefault() is { } back)
        {
            Assert.Equal(0, (await processor.UndoAsync(back.UndoRecord!)).Count, "Vrátiť originál");
            Assert.True(File.Exists(back.Path) && !File.Exists(back.ResultPath!), "the original back in its place");
        }
    }

    [Test]
    public async Task MegaNeverWritesAnotherFileOrOlderDecisions()
    {
        // review of 29. 10. 2026: a file replaced by another one with the same tracks is not the prepared file, and a
        // result made after the batch was prepared (with newer decisions) is never replaced by the batch
        using var work = await SeriesFolderAsync();
        var analysis = await AnalyzeAsync(work.Path);
        var series = analysis.Groups[0];
        series.Decisions.Languages[new SlotKey(TrackType.Subtitles, 0)] = LanguageTag.FromCode("cs");
        var library = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), analysis);
        library.ConfirmSuggestions();
        library.Series = new TitleInfo(MediaKind.Series, "Seriál", 2026);
        var ready = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library).Where(i => i.NeedsWork).ToList();
        var replaced = ready.First(i => i.File.Path.EndsWith("Seriál E2.mkv", StringComparison.Ordinal));
        var processed = ready.First(i => i.File.Path.EndsWith("Seriál E10.mkv", StringComparison.Ordinal));

        // the analysed file is replaced by another release with the same layout (only a track name differs) before the batch is made
        var time = File.GetLastWriteTimeUtc(replaced.File.Path);
        await MergeAsync(replaced.File.Path + ".new", "--track-name", "1:Iné vydanie", TestData.Media("en-und-cz-forced.mkv"));
        File.Move(replaced.File.Path + ".new", replaced.File.Path, overwrite: true);
        File.SetLastWriteTimeUtc(replaced.File.Path, time);
        var store = new Universum.Core.Mega.MegaStore(Path.Combine(work.Path, "mega.json"));
        var batch = store.Add("Test", library.Layout.Root, RuleProfile.Default, OriginalsMode.Keep, [replaced, processed])!;

        // meanwhile the episode 10 is processed in Hromadné spracovanie with other decisions (Slovak audio)
        var index = new LibraryIndex(Path.Combine(work.Path, "library-index.json"));
        var processor = new FileProcessor(await TestData.RequireMkvToolNixAsync(), new ProcessRunner(), new NoRecycleBin(), Path.Combine(work.Path, "_journal"), index);
        series.Decisions.Languages[new SlotKey(TrackType.Audio, 0)] = LanguageTag.FromCode("sk");
        var newer = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library).Single(i => i.File.Path == processed.File.Path);
        Assert.Equal(ProcessingStatus.Done, (await BatchRunner.RunAsync([newer], processor, new OutputOptions(OriginalHandling.Keep)))[0].Status, "processed meanwhile");

        var inspector = await InspectorAsync();
        var job = new Universum.Core.Mega.MegaJob(batch, processor, (path, token) => inspector.InspectAsync(path, token));
        var queue = new Universum.Core.Jobs.JobQueue();
        queue.Add(job);
        await queue.Start();

        string Messages() => string.Join(" | ", job.Messages.Select(m => m.Text));
        var states = batch.Files.ToDictionary(f => Path.GetFileName(f.Path));
        Assert.True(states["Seriál E2.mkv"] is { State: Universum.Core.Mega.MegaFileState.Skipped } other && other.Note.Contains("iný súbor", StringComparison.Ordinal),
            "another file with the same tracks is not written – " + Messages());
        Assert.True(states["Seriál E10.mkv"] is { State: Universum.Core.Mega.MegaFileState.Skipped } older && older.Note.Contains("novší výsledok", StringComparison.Ordinal),
            "the newer result stays – " + Messages());
        var season = Path.Combine(library.Layout.Shows, "Seriál (2026)", "Season 01");
        Assert.True(Directory.EnumerateFiles(season).Single() is var only && Path.GetFileName(only).StartsWith("Seriál S01E10 - ", StringComparison.Ordinal) && Path.GetFileName(only).Contains("SK", StringComparison.Ordinal),
            "only the newer result is in the library: " + string.Join(", ", Directory.EnumerateFiles(season).Select(Path.GetFileName)));
    }

    [Test]
    public async Task MegaBatchIsCompletedAndCorrected()
    {
        // owner, 29. 10. 2026: a waiting batch can be completed with new files and its files corrected
        using var work = await SeriesFolderAsync();
        var analysis = await AnalyzeAsync(work.Path);
        var series = analysis.Groups[0];
        series.Decisions.Languages[new SlotKey(TrackType.Subtitles, 0)] = LanguageTag.FromCode("cs");
        var library = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), analysis);
        library.ConfirmSuggestions();
        library.Series = new TitleInfo(MediaKind.Series, "Seriál", 2026);
        var ready = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library).Where(i => i.NeedsWork).ToList();
        var episodes = ready.Where(i => i.File.Path.Contains("Sezóna", StringComparison.Ordinal)).ToList();
        var others = ready.Except(episodes).ToList();
        var store = new Universum.Core.Mega.MegaStore(Path.Combine(work.Path, "mega.json"));
        var first = store.Add("Prvá", library.Layout.Root, RuleProfile.Default, OriginalsMode.Keep, [episodes[0]])!;
        var second = store.Add("Druhá", library.Layout.Root, RuleProfile.Default, OriginalsMode.Keep, [episodes[1]])!;

        // corrected: Slovak audio for the group; the file of the other batch stays out, new files are added
        series.Decisions.Languages[new SlotKey(TrackType.Audio, 0)] = LanguageTag.FromCode("sk");
        var corrected = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library).Where(i => i.NeedsWork).ToList();
        var profile = RuleProfile.Default with { SubtitleLanguages = ["cs", "sk", "en"] };
        var (added, changed) = store.Put(first, corrected, profile, null);
        Assert.Equal(1, changed, "its file got the new decisions");
        Assert.Equal(corrected.Count - 2, added, "the other files added, the file of the second batch left out");
        Assert.True(second.Files.Count == 1 && !first.Files.Any(f => f.Path == episodes[1].File.Path), "a file stays in one batch");
        var file = first.Files.Single(f => f.Path == episodes[0].File.Path);
        Assert.True(file.Languages.Values.Any(l => l.Primary == "sk") && file.Profile == profile, "new decisions and the profile they were planned with");
        Assert.True(new Universum.Core.Mega.MegaStore(Path.Combine(work.Path, "mega.json")).Batches[0].Files.Count == first.Files.Count, "saved");
        Assert.True(others.Count > 0, "fixture has more files");
    }

    [Test]
    public async Task AlreadyInLibraryIsKnownAtTheAnalysis()
    {
        // owner, 29. 10. 2026: an original whose result is already in the library is shown so before the run
        using var work = await SeriesFolderAsync();
        var analysis = await AnalyzeAsync(work.Path);
        analysis.Groups[0].Decisions.Languages[new SlotKey(TrackType.Subtitles, 0)] = LanguageTag.FromCode("cs");
        var library = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), analysis);
        library.ConfirmSuggestions();
        library.Series = new TitleInfo(MediaKind.Series, "Seriál", 2026);
        var items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library);
        var written = items.First(i => i.NeedsWork && i.File.Path.EndsWith("Seriál E2.mkv", StringComparison.Ordinal));
        var index = new LibraryIndex(Path.Combine(work.Path, "library-index.json"));
        var processor = new FileProcessor(await TestData.RequireMkvToolNixAsync(), new ProcessRunner(), new NoRecycleBin(), Path.Combine(work.Path, "_journal"), index);
        Assert.Equal(ProcessingStatus.Done, (await BatchRunner.RunAsync([written], processor, new OutputOptions(OriginalHandling.Keep)))[0].Status, "written");

        var fingerprints = new Dictionary<string, string>(Paths.Comparer);
        foreach (var item in items.Where(i => i.NeedsWork))
        {
            fingerprints[Path.GetFullPath(item.File.Path)] = await LibraryIndex.FingerprintAsync(item.File.Path);
        }

        var marked = BatchPlanner.MarkAlreadyInLibrary(BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library), index, fingerprints);
        var again = marked.Single(i => i.File.Path == written.File.Path);
        Assert.True(again is { Status: BatchStatus.Unchanged, NeedsWork: false, AlreadyInLibraryAt: not null }, "already in the library: " + again.Status);
        Assert.True(marked.Where(i => i.File.Path != written.File.Path).All(i => i.AlreadyInLibraryAt is null), "the others are not");

        // owner, 31. 10. 2026: Revízia – the file is written again as a new version (the earlier one goes once it is verified)
        analysis.Groups[0].Decisions.Revisions.Add(written.File.Path);
        var revised = BatchPlanner.MarkAlreadyInLibrary(BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library), index, fingerprints)
            .Single(i => i.File.Path == written.File.Path);
        Assert.True(revised is { NeedsWork: true, AlreadyInLibraryAt: null, Plan.Revision: true }, "a revision is written again: " + revised.Status);
        Assert.True(Universum.Core.Mega.MegaFile.From(revised).Revision, "a MEGA batch keeps the revision");
        analysis.Groups[0].Decisions.Revisions.Clear();

        // other decisions: another result, not the same – it is written
        analysis.Groups[0].Decisions.Languages[new SlotKey(TrackType.Audio, 0)] = LanguageTag.FromCode("sk");
        var changed = BatchPlanner.MarkAlreadyInLibrary(BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library), index, fingerprints);
        Assert.True(changed.Single(i => i.File.Path == written.File.Path) is { NeedsWork: true, AlreadyInLibraryAt: null }, "other decisions are written");
    }

    [Test]
    public async Task RunWritesSeriesIntoTheLibrary()
    {
        using var work = await SeriesFolderAsync();
        var analysis = await AnalyzeAsync(work.Path);
        analysis.Groups[0].Decisions.Languages[new SlotKey(TrackType.Subtitles, 0)] = LanguageTag.FromCode("cs");
        var library = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), analysis);
        library.ConfirmSuggestions();
        library.Series = new TitleInfo(MediaKind.Series, "Seriál", 2026);
        var items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library);
        var progress = new List<BatchProgress>();

        var results = await RunAsync(work.Path, items, progress);

        Assert.Equal(5, results.Count, "every file goes into the library");
        Assert.True(results.All(r => r.Status == ProcessingStatus.Done), string.Join("; ", results.SelectMany(r => r.Messages)));
        var season = Path.Combine(library.Layout.Shows, "Seriál (2026)", "Season 01");
        Assert.True(File.Exists(Path.Combine(season, "Seriál S01E02 - CZ EN SD H264 SMALL.mkv")), string.Join(", ", Directory.EnumerateFiles(season).Select(Path.GetFileName)));
        Assert.True(File.Exists(Path.Combine(season, "Seriál S01E10 - CZ EN SD H264 SMALL.mkv")), "episode 10");
        Assert.True(File.Exists(Path.Combine(season, "Seriál S01E01 - CZ SD H264 SMALL.mkv")), "confirmed suggestion for the loose file");
        Assert.Equal(5, progress.Count(p => p.Result is not null), "a result per file");

        var inLibrary = await AnalyzeAsync(Path.Combine(library.Layout.Shows, "Seriál (2026)"));
        var again = LibraryJob.Guess(library.Layout, inLibrary);
        Assert.True(again is { Kind: MediaKind.Series, KindConfirmed: false }, "the kind is only proposed");
        again.Kind = MediaKind.Series;
        again.Series = library.Series;
        var plan = BatchPlanner.Plan(inLibrary, BatchTemplate.RulesOnly, library: again);
        Assert.True(plan.All(i => i.Status == BatchStatus.Unchanged), string.Join("; ", plan.Select(i => i.Status + " " + Path.GetFileName(i.File.Path))));
    }

    [Test]
    public async Task StopAfterCurrentFile()
    {
        using var work = await SeriesFolderAsync();
        var analysis = await AnalyzeAsync(work.Path);
        analysis.Groups[0].Decisions.Languages[new SlotKey(TrackType.Subtitles, 0)] = LanguageTag.FromCode("cs");
        var library = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), analysis);
        library.ConfirmSuggestions();
        library.Series = new TitleInfo(MediaKind.Series, "Seriál", 2026);
        var control = new BatchControl();
        var results = await RunAsync(work.Path, BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library),
            new SyncProgress<BatchProgress>(p => { if (p.Result is not null) { control.StopAfterCurrent = true; } }), control);
        Assert.Equal(1, results.Count, "stopped after the first file");
    }

    [Test]
    public async Task SimilarTrackSuggestsLanguage()
    {
        using var work = new Work();
        // episode 1: Czech dub tagged; episode 2: same dub without language and name
        var tagged = Path.Combine(work.Path, "E1.mkv");
        var untagged = Path.Combine(work.Path, "E2.mkv");
        File.Copy(TestData.Media("en-und-cz-forced.mkv"), tagged);
        File.Copy(TestData.Media("en-und-cz-forced.mkv"), untagged);
        await PropEditAsync(tagged, "--edit", "track:a2", "--set", "language=cs", "--delete", "name");
        await PropEditAsync(untagged, "--edit", "track:a2", "--delete", "name");
        var analysis = await AnalyzeAsync(work.Path);
        Assert.Equal(2, analysis.Groups.Count, "different structure");

        BatchPlanner.Suggest(analysis);
        var group = analysis.GroupOf(Path.GetFullPath(untagged))!;
        var suggestion = group.Suggestions[new SlotKey(TrackType.Audio, 1)];
        Assert.Equal(("cs", Confidence.Medium, EvidenceSource.Similarity), (suggestion.Language.Primary, suggestion.Confidence, suggestion.Source));
        var item = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly).Single(i => i.Group == group);
        Assert.Equal(BatchStatus.NeedsReview, item.Status, "a suggestion is not used before confirmation");
    }

    [Test]
    public async Task AcceptSuggestionsTakesTheLanguageSuggestion()
    {
        using var work = new Work();
        var tagged = Path.Combine(work.Path, "E1.mkv");
        var untagged = Path.Combine(work.Path, "E2.mkv");
        File.Copy(TestData.Media("en-und-cz-forced.mkv"), tagged);
        File.Copy(TestData.Media("en-und-cz-forced.mkv"), untagged);
        await PropEditAsync(tagged, "--edit", "track:a2", "--set", "language=cs", "--delete", "name");
        await PropEditAsync(untagged, "--edit", "track:a2", "--delete", "name");
        var analysis = await AnalyzeAsync(work.Path);
        BatchPlanner.Suggest(analysis);
        var group = analysis.GroupOf(Path.GetFullPath(untagged))!;
        var key = new SlotKey(TrackType.Audio, 1);

        Assert.True(BatchPlanner.AcceptLanguageSuggestions(group) >= 1, "the suggestion accepted");
        Assert.Equal("cs", group.Decisions.Languages[key].Primary);
        group.Decisions.Languages[key] = LanguageTag.FromCode("sk");
        BatchPlanner.AcceptLanguageSuggestions(group);
        Assert.Equal("sk", group.Decisions.Languages[key].Primary, "a language chosen already stays");
    }

    [Test]
    public async Task TargetFolderInsideIsNotAnalysed()
    {
        using var work = await SeriesFolderAsync();
        var output = Directory.CreateDirectory(Path.Combine(work.Path, "_výsledok", "Sezóna 1")).FullName;
        File.Copy(TestData.Media("cz-only.mkv"), Path.Combine(output, "x.mkv"));
        var analysis = await BatchAnalyzer.AnalyzeAsync(work.Path, recursive: true, await InspectorAsync(), excludeDirectories: [Path.Combine(work.Path, "_výsledok")]);
        Assert.Equal(5, analysis.FileCount, "results in the target folder are skipped");
    }

    [Test]
    public async Task OriginalsInTheOutputFolderAreFound()
    {
        // the owner keeps the streams in the output folder (27. 10. 2026): only MOVIES and TVSHOWS hold results
        using var work = await SeriesFolderAsync();
        var layout = new LibraryLayout(work.Path);
        layout.EnsureCreated();
        File.Copy(TestData.Media("cz-only.mkv"), Path.Combine(layout.Movies, "Výsledok (2026).mkv"));
        File.Copy(TestData.Media("cz-only.mkv"), Path.Combine(layout.Shows, "Výsledok S01E01.mkv"));
        var analysis = await BatchAnalyzer.AnalyzeAsync(work.Path, recursive: true, await InspectorAsync(), excludeDirectories: layout.ResultFolders);
        Assert.Equal(5, analysis.FileCount, "the originals beside MOVIES and TVSHOWS are found, the results are not");
        Assert.True(BatchAnalyzer.FindFiles(layout.Root, true, layout.ResultFolders).Files.All(f => !f.Contains("Výsledok", StringComparison.Ordinal)), "results skipped");
    }

    [Test]
    public async Task DecisionInOneGroupSuggestsAnother()
    {
        using var work = new Work();
        var full = Path.Combine(work.Path, "E1.mkv");
        var shorter = Path.Combine(work.Path, "E2.mkv");
        File.Copy(TestData.Media("en-und-cz-forced.mkv"), full);
        await MergeAsync(shorter, "--audio-tracks", "2", TestData.Media("en-und-cz-forced.mkv"));
        await PropEditAsync(full, "--edit", "track:a2", "--delete", "name");
        await PropEditAsync(shorter, "--edit", "track:a1", "--delete", "name");
        var analysis = await AnalyzeAsync(work.Path);
        var first = analysis.GroupOf(Path.GetFullPath(full))!;
        var second = analysis.GroupOf(Path.GetFullPath(shorter))!;
        BatchPlanner.Suggest(analysis);
        Assert.True(!second.Suggestions.ContainsKey(new SlotKey(TrackType.Audio, 0)), "nothing known yet");

        first.Decisions.Languages[new SlotKey(TrackType.Audio, 1)] = LanguageTag.FromCode("cs");
        BatchPlanner.Suggest(analysis);
        Assert.Equal("cs", second.Suggestions[new SlotKey(TrackType.Audio, 0)].Language.Primary, "the same dub in the shorter file");
    }

    [Test]
    public async Task RoomOnTheDiskIsCheckedBeforeTheRun()
    {
        // owner, 21. 11. 2026: a run must not stop halfway on a full disk – Superrýchle needs almost no room, a copy its size
        using var work = new Work();
        File.Copy(TestData.Media("cz-only.mkv"), Path.Combine(work.Path, "Vymyslený film (2020).mkv"));
        var analysis = await AnalyzeAsync(work.Path);
        var library = LibraryJob.Guess(new LibraryLayout(Path.Combine(work.Path, "OUTPUT")), analysis);
        library.ConfirmSuggestions();
        var items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library).Where(i => i.NeedsWork).ToList();
        Assert.Equal(1, items.Count, "the film goes into the library – " + string.Join(", ", BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly, library: library).Select(i => i.Status)));
        var size = new FileInfo(items[0].File.Path).Length;

        var copy = BatchSpace.Shortages(items, new OutputOptions(OriginalHandling.Keep), _ => DiskSpace.Reserve);
        Assert.True(copy.Count == 1 && copy[0].Needed == size + DiskSpace.Reserve && copy[0].Free == DiskSpace.Reserve, "a copy needs the file's size and the reserve");
        if (items[0].Plan.Method != Universum.Core.Planning.WriteMethod.Remux)
        {
            Assert.Equal(0, BatchSpace.Shortages(items, new OutputOptions(OriginalHandling.Delete, MoveIntoLibrary: true), _ => DiskSpace.Reserve).Count,
                "Superrýchle moves the original – only the reserve is needed");
        }

        Assert.Equal(0, BatchSpace.Shortages(items, new OutputOptions(OriginalHandling.Keep), _ => null).Count, "a disk of unknown room is not refused");
        Assert.True(DiskSpace.NotEnough("E:\\", 120L << 20, 4200L << 20) == "not enough free space on E:\\: 120 MB free, 4200 MB needed", "the words of the processing log read the message");
    }

    [Test]
    public async Task TheGuardStopsWorkOnAFullDisk()
    {
        using var guard = new DiskGuard([Path.GetTempPath()], CancellationToken.None, TimeSpan.FromMilliseconds(50));
        guard.Check();
        Assert.True(guard.FullDisk is null || DiskSpace.Free(Path.GetTempPath()) < DiskSpace.Reserve / 2, "a disk with room does not stop the work");
        using var cancelled = new CancellationTokenSource();
        using var linked = new DiskGuard([Path.GetTempPath()], cancelled.Token);
        cancelled.Cancel();
        Assert.True(linked.Token.IsCancellationRequested && linked.FullDisk is null, "the caller's cancel passes through, no full disk said");
        await Task.CompletedTask;
    }

    [Test]
    public void ChaptersAddedEverySoLong()
    {
        // owner, 21. 11. 2026: chapters added in Hromadné – a structure without names of its own, every 10 minutes
        var file = new MediaFile
        {
            Path = "x.mkv",
            Duration = TimeSpan.FromMinutes(25),
            Tracks = [new MediaTrack { Id = 0, Type = TrackType.Video }, new MediaTrack { Id = 1, Type = TrackType.Audio, Language = new LanguageTag("cze", "cs") }],
        };
        var group = new BatchGroup(StructureSignature.Of(file), 0);
        group.Files.Add(file);
        var analysis = new BatchAnalysis("/", false, [group], [], []);
        Assert.True(BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly).Single().Target.NewChapters is null, "without a choice the file's chapters stay");
        group.Decisions.ChaptersEvery["x.mkv"] = TimeSpan.FromMinutes(10);
        var item = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly).Single();
        Assert.Equal("00:00:00.000 Kapitola 01, 00:10:00.000 Kapitola 02, 00:20:00.000 Kapitola 03",
            string.Join(", ", item.Target.NewChapters!.Select(c => $"{c.Start:hh\\:mm\\:ss\\.fff} {c.Name}")), "three chapters over 25 minutes");
        Assert.True(item.Plan.Changes.Any(c => c.Kind == Universum.Core.Planning.ChangeKind.Chapters), "planned as a change");
    }

    [Test]
    public void ACoverStoredAsAVideoTrackIsLeftOut()
    {
        // owner, 22. 11. 2026: a film stopped by a second video track – a cover; it is suggested to be left out (the check
        // box Odstrániť ticked), a second picture of a film waits for the user, and the last picture stays always
        MediaFile Film(string path, string second, long? frames) => new()
        {
            Path = path,
            Tracks =
            [
                new MediaTrack { Id = 0, Type = TrackType.Video, Codec = "HEVC/H.265/MPEG-H", PixelDimensions = "1920x1080", StatisticsFrames = 150000 },
                new MediaTrack { Id = 1, Type = TrackType.Video, Codec = second, PixelDimensions = "600x900", StatisticsFrames = frames },
                new MediaTrack { Id = 2, Type = TrackType.Audio, Language = new LanguageTag("slo", "sk") },
                new MediaTrack { Id = 3, Type = TrackType.Audio, Language = new LanguageTag("ita", "it") },
            ],
        };

        var covered = new[] { Film("/f/a.mkv", "MJPEG", 1), Film("/f/b.mkv", "MJPEG", null) };
        var group = BatchGroup.Of(StructureSignature.Of(covered[0]), 0, covered);
        Assert.True(group.Decisions.Removed.SetEquals([new SlotKey(TrackType.Video, 1)]), "the cover suggested to be left out, the film not");
        var analysis = new BatchAnalysis("/", false, [group], [], []);
        var items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly);
        Assert.True(items.All(i => i.Status != BatchStatus.NeedsReview && i.Target.Tracks.Count(t => t.Type == TrackType.Video) == 1 &&
                                   i.Target.RemovedFromFile.Single().Id == 1),
            "one picture left: the files need no check");
        Assert.Sequence(["--video-tracks", "0"], MkvToolNixArguments.Remux(items[0].Target, "a.mkv", "o.mkv").SkipWhile(a => a != "--video-tracks").Take(2),
            "only the film's picture is written");

        group.Decisions.Removed.Add(new SlotKey(TrackType.Video, 0));
        items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly);
        Assert.True(items.All(i => i.Target.Tracks.Count(t => t.Type == TrackType.Video) == 2 && i.Reasons.Any(r => r.Kind == ReviewReasonKind.MultipleVideoTracks)),
            "never all pictures left out – the file waits for a check");

        var twoFilms = new[] { Film("/g/a.mkv", "AVC/H.264/MPEG-4p10", 140000) };
        Assert.True(BatchGroup.Of(StructureSignature.Of(twoFilms[0]), 0, twoFilms).Decisions.Removed.Count == 0, "two pictures of a film: nothing suggested");
        var oneCover = new[] { Film("/h/a.mkv", "MJPEG", 1), Film("/h/b.mkv", "AVC/H.264/MPEG-4p10", 140000) };
        Assert.True(BatchGroup.Of(StructureSignature.Of(oneCover[0]), 0, oneCover).Decisions.Removed.Count == 0, "a picture only in some files of the group: nothing suggested");

        Assert.True(new MediaTrack { Id = 0, Type = TrackType.Video, CodecId = "V_MJPEG" }.IsStillPicture && new MediaTrack { Id = 0, Type = TrackType.Video, Codec = "PNG" }.IsStillPicture &&
                    !new MediaTrack { Id = 0, Type = TrackType.Video, Codec = "MJPEG", StatisticsFrames = 5000 }.IsStillPicture &&
                    !new MediaTrack { Id = 0, Type = TrackType.Video, Codec = "AVC/H.264/MPEG-4p10" }.IsStillPicture &&
                    !new MediaTrack { Id = 0, Type = TrackType.Audio, Codec = "PNG" }.IsStillPicture,
            "a picture is known by its codec and its frames");

        // a title in two variants – one with the cover: the pictures shown first, the cover only in its variant
        var plain = BatchGroup.Of("p", 0, [new MediaFile { Path = "/t/1.mkv", Tracks = [covered[0].Tracks[0], covered[0].Tracks[2], covered[0].Tracks[3]] }]);
        var title = BatchTitles.Of([plain, group], _ => "F|film").Single();
        Assert.Equal("Video 1=3, Video 2=2, Audio 1=3, Audio 2=3",
            string.Join(", ", BatchTitles.Slots(title).Select(s => $"{s.Key}={s.FileCount}")), "the n-th picture of each variant together");
    }

    [Test]
    public void TheWrittenLanguageIsCheckedByTheSpeech()
    {
        // owner, 9. 12. 2026: a Czech dub written as "eng" – the speech checks the written language on a sample of the
        // series; a sure other language corrects it, Czech against Slovak is never told on these few pieces
        MediaFile Episode(int number) => new()
        {
            Path = $"/s/Vymyslený seriál S01E{number:00}.mkv",
            Duration = TimeSpan.FromMinutes(25),
            Tracks =
            [
                new MediaTrack { Id = 0, Type = TrackType.Video, Codec = "AVC/H.264/MPEG-4p10" },
                new MediaTrack { Id = 1, Type = TrackType.Audio, Language = new LanguageTag("eng", "en") },
            ],
        };

        var episodes = Enumerable.Range(1, 7).Select(Episode).ToList();
        var group = BatchGroup.Of(StructureSignature.Of(episodes[0]), 0, episodes);
        var sample = SpeechTargets.Checks([group], series: true);
        Assert.True(sample.Select(t => Path.GetFileName(t.File.Path)).SequenceEqual(["Vymyslený seriál S01E01.mkv", "Vymyslený seriál S01E04.mkv", "Vymyslený seriál S01E07.mkv"]) &&
                    sample.All(t => t.Check && !t.ForGroup), "the first, middle and last episode: " + string.Join(", ", sample.Select(t => Path.GetFileName(t.File.Path))));
        Assert.True(SpeechTargets.ChecksToFollow([group]).Count == 0, "nothing heard yet – nothing follows");

        SpokenLanguageResult Heard(string language, params string[] pieces) =>
            new(language, 1, [.. pieces.Select((l, i) => new SpeechPiece(TimeSpan.FromMinutes(i), l, 0.9))], pieces.Distinct().Count() > 1 ? "úseky: …" : null);
        Assert.True(SpeechTargets.KeepCheck(sample[0], Heard("cs", "cs", "cs")) is { Primary: "cs" }, "Czech heard surely");
        Assert.True(SpeechTargets.KeepCheck(sample[1], Heard("cs", "cs")) is null, "a single piece is not sure");
        Assert.True(SpeechTargets.KeepCheck(sample[2], Heard("en", "en", "en")) is { Primary: "en" }, "English as written");
        var follow = SpeechTargets.ChecksToFollow([group]);
        Assert.True(follow.Count == 4 && follow.All(t => t.Check) && follow.All(t => !group.IsSpeechChecked(t.File.Path, t.Key)),
            "the sample contradicted the file: the other episodes are checked too – " + follow.Count);

        var analysis = new BatchAnalysis("/s", false, [group], [], []);
        var items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly);
        var first = items.Single(i => i.File == episodes[0]);
        Assert.True(first.Target.Tracks.Single(t => t.Type == TrackType.Audio).Language.Primary == "cs" &&
                    BatchPlanner.Evidence(episodes[0].Tracks[1], new SlotKey(TrackType.Audio, 0), group, episodes[0].Path) is { Source: EvidenceSource.SpeechCheck, Confidence: Confidence.High, Detail: not null },
            "the written English corrected to Czech, by itself");
        Assert.True(items.Where(i => i.File != episodes[0]).All(i => i.Target.Tracks.Single(t => t.Type == TrackType.Audio).Language.Primary == "en"),
            "the written language stays where the speech did not say surely otherwise");

        // a written Czech heard as Slovak stays Czech (the few pieces do not tell them apart)
        var czech = new MediaFile { Path = "/f/Vymyslený film.mkv", Duration = TimeSpan.FromMinutes(90), Tracks = [episodes[0].Tracks[0], new MediaTrack { Id = 1, Type = TrackType.Audio, Language = new LanguageTag("cze", "cs") }] };
        var film = BatchGroup.Of(StructureSignature.Of(czech), 0, [czech]);
        var check = SpeechTargets.Checks([film], series: false).Single();
        Assert.True(SpeechTargets.KeepCheck(check, Heard("sk", "sk", "sk")) is { Primary: "cs" } && SpeechTargets.Checks([film], series: false).Count == 0,
            "Czech stays Czech; a checked track is not checked again");

        // the user's own choice is never checked
        group.Decisions.Languages[new SlotKey(TrackType.Audio, 0)] = LanguageTag.FromCode("en");
        Assert.True(SpeechTargets.ChecksToFollow([group]).Count == 0, "decided by the user – not checked");
    }

    [Test]
    public void TracksLeftOutByTheUser()
    {
        // owner, 21. 11. 2026: any subtitles can be left out, even all of them; the last sound of a file never
        var file = new MediaFile
        {
            Path = "x.mkv",
            Tracks =
            [
                new MediaTrack { Id = 0, Type = TrackType.Video },
                new MediaTrack { Id = 1, Type = TrackType.Audio, Language = new LanguageTag("cze", "cs") },
                new MediaTrack { Id = 2, Type = TrackType.Subtitles, Language = new LanguageTag("cze", "cs") },
                new MediaTrack { Id = 3, Type = TrackType.Subtitles, Language = new LanguageTag("cze", "cs"), Name = "cz empty" },
            ],
        };
        var group = new BatchGroup(StructureSignature.Of(file), 0);
        group.Files.Add(file);
        var analysis = new BatchAnalysis("/", false, [group], [], []);
        group.Decisions.Removed.Add(new SlotKey(TrackType.Subtitles, 1));
        var item = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly).Single();
        Assert.Sequence([2], item.Target.Tracks.Where(t => t.Type == TrackType.Subtitles).Select(t => t.TrackId), "the second subtitles left out");

        group.Decisions.Removed.Add(new SlotKey(TrackType.Subtitles, 0));
        group.Decisions.Removed.Add(new SlotKey(TrackType.Audio, 0));
        group.Decisions.Kept.Add(new SlotKey(TrackType.Subtitles, 0));
        item = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly).Single();
        Assert.True(!item.Target.Tracks.Any(t => t.Type == TrackType.Subtitles) && item.Target.Tracks.Any(t => t.Type == TrackType.Audio),
            "all subtitles left out (over Kept); the only sound stays");
    }

    [Test]
    public void ForcedFromSubtitleCountsWithoutConfirmation()
    {
        var file = new MediaFile
        {
            Path = "x.mkv",
            Tracks =
            [
                new MediaTrack { Id = 0, Type = TrackType.Video },
                new MediaTrack { Id = 1, Type = TrackType.Audio, Language = new LanguageTag("eng", "en") },
                new MediaTrack { Id = 2, Type = TrackType.Subtitles, Language = new LanguageTag("cze", "cs"), StatisticsFrames = 1200 },
                new MediaTrack { Id = 3, Type = TrackType.Subtitles, Language = new LanguageTag("cze", "cs"), StatisticsFrames = 37 },
            ],
        };
        var group = new BatchGroup(StructureSignature.Of(file), 0);
        group.Files.Add(file);
        var analysis = new BatchAnalysis("/", false, [group], [], []);

        // owner, 30. 10. 2026: the rules take the small amount as forced at once (UNIVERSUM's suggestion, no confirmation)
        BatchPlanner.Suggest(analysis);
        var item = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly).Single();
        Assert.True(item.Target.For(3) is { Role: TrackRole.Forced, Name: "Forced", Flags.Forced: true } && item.Target.For(2).Flags.Default,
            "37 of 1200 subtitles: forced; foreign audio – the full Czech default");

        group.Decisions.Forced[new SlotKey(TrackType.Subtitles, 1)] = false;
        item = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly).Single();
        Assert.True(item.Target.For(3) is { Role: TrackRole.Main, Name: null, Flags.Forced: false }, "the user's choice wins");
    }

    // owner, 15. 11. 2026: a group is made by the languages of the tracks, not by their formats – one film kept its ASS
    // because the first film of its group had SRT at that place and Previesť na SRT was not offered
    [Test]
    public void ToSrtIsOfferedWhenAnyFileOfTheGroupHasAnotherFormat()
    {
        static MediaFile Film(string path, string forcedCodec) => new()
        {
            Path = path,
            ContainerType = "Matroska",
            Tracks =
            [
                new MediaTrack { Id = 0, Type = TrackType.Video, CodecId = "V_MPEG4/ISO/AVC" },
                new MediaTrack { Id = 1, Type = TrackType.Audio, CodecId = "A_AC3", Language = new LanguageTag("cze", "cs") },
                new MediaTrack { Id = 2, Type = TrackType.Subtitles, IsTextSubtitles = true, CodecId = "S_TEXT/UTF8", Codec = "SubRip/SRT", Language = new LanguageTag("cze", "cs"), Flags = new TrackFlags(Forced: true) },
                new MediaTrack { Id = 3, Type = TrackType.Subtitles, IsTextSubtitles = true, CodecId = forcedCodec, Codec = forcedCodec == "S_TEXT/ASS" ? "SubStationAlpha" : "SubRip/SRT", Language = new LanguageTag("cze", "cs"), Flags = new TrackFlags(Forced: true) },
                new MediaTrack { Id = 4, Type = TrackType.Subtitles, IsTextSubtitles = true, CodecId = "S_TEXT/UTF8", Codec = "SubRip/SRT", Language = new LanguageTag("cze", "cs") },
            ],
        };

        var first = Film("/vstup/Prvy vymysleny film (2020).mkv", "S_TEXT/UTF8");
        var second = Film("/vstup/Druhy vymysleny film (2021).mkv", "S_TEXT/ASS");
        Assert.Equal(StructureSignature.Of(first), StructureSignature.Of(second), "the same group: the formats are not part of the structure");
        var group = new BatchGroup(StructureSignature.Of(first), 0);
        group.Files.AddRange([first, second]);
        var place = new SlotKey(TrackType.Subtitles, 1);
        Assert.True(group.ToSrtCandidates(place) is [{ CodecId: "S_TEXT/ASS" }] && group.ToSrtCandidates(new SlotKey(TrackType.Subtitles, 0)).Count == 0,
            "the ASS of the second film is found although the first has SRT there");

        group.Decisions.ToSrt.Add(place);
        var analysis = new BatchAnalysis("/", false, [group], [], []);
        var items = BatchPlanner.Plan(analysis, BatchTemplate.RulesOnly);
        Assert.True(items.Single(i => i.File == first).Target.Tracks.All(t => !t.ToSrt), "the first film: SRT already, nothing to write");
        Assert.True(items.Single(i => i.File == second).Target.For(3).ToSrt, "the second film: its ASS written as SRT");
    }

    [Test]
    public void TemplateJsonRoundTrip()
    {
        var copy = BatchTemplate.FromJson(FilmCzEn.ToJson());
        Assert.Equal(FilmCzEn.Name, copy.Name);
        Assert.Sequence(FilmCzEn.Slots, copy.Slots, "slots");
        Assert.True(FilmCzEn.ToJson().Contains("\"Forced\"", StringComparison.Ordinal), "enums as text");
    }

    [Test]
    public async Task CacheAnswersUnchangedFiles()
    {
        using var work = new Work();
        var file = Path.Combine(work.Path, "a.mkv");
        File.Copy(TestData.Media("en-und-cz-forced.mkv"), file);
        var cacheFile = Path.Combine(work.Path, "cache.json");
        var first = new CachingInspector(await InspectorAsync(), cacheFile);
        var original = await first.InspectAsync(file);
        first.Save();

        var second = new CachingInspector(await InspectorAsync(), cacheFile);
        var cached = await second.InspectAsync(file);
        Assert.Equal(1, second.Hits, "answered from the cache");
        Assert.Sequence(original.Tracks.Select(t => (t.Id, t.Language, t.Flags, t.Name)), cached.Tracks.Select(t => (t.Id, t.Language, t.Flags, t.Name)), "same tracks");

        await PropEditAsync(file, "--edit", "track:a1", "--set", "name=changed");
        Assert.Equal("changed", (await second.InspectAsync(file)).TracksOf(TrackType.Audio).First().Name, "changed file read again");
    }

    [Test]
    public async Task SubtitleTextIsExtracted()
    {
        var installation = await TestData.RequireMkvToolNixAsync();
        var file = await (await InspectorAsync()).InspectAsync(TestData.Media("en-und-cz-forced.mkv"));
        var czech = file.TracksOf(TrackType.Subtitles).Single(t => t.Name == "Czech full");
        var text = await SubtitleText.ExtractAsync(installation, new ProcessRunner(), file, czech);
        Assert.Equal("Dobrý den, jak se máte?\nDěkuji, mám se dobře.", text);
    }

    [Test]
    public void TextLanguages()
    {
        const string czech = "Ahoj, jak se máš? Já jsem v pořádku, děkuji. Nevím, co mám dělat, ale musím to udělat ještě dnes. " +
                             "Proč jsi mi to neřekl dřív? Když to nevím, tak se nemůžu rozhodnout. Tohle je opravdu těžké, jo.";
        const string slovak = "Ahoj, ako sa máš? Ja som v poriadku, ďakujem. Neviem, čo mám robiť, ale musím to urobiť ešte dnes. " +
                              "Prečo si mi to nepovedal skôr? Keď to neviem, tak sa nemôžem rozhodnúť. Toto je naozaj ťažké, hej.";
        const string english = "Hello, how are you? I am fine, thank you. I don't know what to do, but I have to do it today. " +
                               "Why didn't you tell me before? If I do not know it, I can't decide. This is really hard, you know.";
        Assert.Equal("cs", TextLanguageDetector.Detect(czech));
        Assert.Equal("sk", TextLanguageDetector.Detect(slovak));
        Assert.Equal("en", TextLanguageDetector.Detect(english));
        Assert.Equal<string?>(null, TextLanguageDetector.Detect("Ahoj, ako sa máš?"), "too short");
        Assert.Equal("ru", TextLanguageDetector.Detect(string.Concat(Enumerable.Repeat("Привет, как дела? Я не знаю, что делать. ", 6))));
    }

    [Test]
    public void SubtitleCleaning() =>
        Assert.Equal(
            "Ahoj\nAko sa máš?",
            SubtitleText.Clean("[Script Info]\nTitle: x\nFormat: Layer, Start, End, Text\nDialogue: 0,0:00:01.00,0:00:02.00,Default,,0,0,0,,{\\i1}Ahoj{\\i0}\n\n1\n00:00:03,000 --> 00:00:04,000\n<i>Ako sa máš?</i>\n"));

    [Test]
    public void NaturalSort() =>
        Assert.Sequence(["E1.mkv", "E2.mkv", "e3.mkv", "E10.mkv", "E10a.mkv"], new[] { "E10.mkv", "e3.mkv", "E2.mkv", "E10a.mkv", "E1.mkv" }.Order(NaturalComparer.Instance), "order");

    /// <summary>Season folder with three episodes of one structure, a clean Czech file, a foreign-only file and a left-over temporary file.</summary>
    private static async Task<Work> SeriesFolderAsync()
    {
        var work = new Work();
        var season = Directory.CreateDirectory(Path.Combine(work.Path, "Sezóna 1")).FullName;
        foreach (var name in new[] { "Seriál E2.mkv", "Seriál E10.mkv", "Seriál E3.mkv" })
        {
            File.Copy(TestData.Media("en-und-cz-forced.mkv"), Path.Combine(season, name));
        }

        File.Copy(TestData.Media("en-und-cz-forced.mkv"), Path.Combine(season, "Seriál E5.universum-tmp.mkv"));
        File.Copy(TestData.Media("en-und-cz-forced.mkv"), Path.Combine(season, "Seriál E6.0a1b2c3d.universum-tmp"));
        File.Copy(TestData.Media("cz-only.mkv"), Path.Combine(work.Path, "cz-only.mkv"));
        var english = Path.Combine(work.Path, "en-only.mkv");
        await MergeAsync(english, "--audio-tracks", "1", "--subtitle-tracks", "5", TestData.Media("en-und-cz-forced.mkv"));
        return work;
    }

    private static async Task<BatchAnalysis> AnalyzeAsync(string folder) =>
        await BatchAnalyzer.AnalyzeAsync(folder, recursive: true, await InspectorAsync());

    private static async Task<IMediaInspector> InspectorAsync() => new MkvMergeInspector(await TestData.RequireMkvToolNixAsync(), new ProcessRunner());

    /// <summary>Films: every file confirmed under its own (guessed) title.</summary>
    private static LibraryJob Library(string root, BatchAnalysis analysis)
    {
        var job = LibraryJob.Guess(new LibraryLayout(Path.Combine(root, "OUTPUT")), analysis);
        job.Kind = MediaKind.Movie;
        job.ConfirmSuggestions();
        foreach (var (path, title) in job.Movies.ToList())
        {
            job.Movies[path] = title with { Year = title.Year ?? 2026 };
        }

        return job;
    }

    [Test]
    public void NapovedkynaRemembersSeriesProcessedRegularly()
    {
        // owner, 30. 10. 2026: a series processed before gets its title at once – no search (all names invented)
        using var work = new Work();
        string P(string root, params string[] parts)
        {
            var path = Path.GetFullPath(Path.Combine([work.Path, root, .. parts]));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
            return path;
        }

        var output = Path.Combine(work.Path, "OUTPUT");
        var memory = new SeriesMemory(Path.Combine(work.Path, "napovedkyna.json"));
        var series = new TitleInfo(MediaKind.Series, "Vymyslený seriál", 2025, 4242);
        var week1 = new[] { P("Stiahnute", "Vymysleny.Serial.S01E01.1080p.WEB.mkv"), P("Stiahnute", "Vymysleny.Serial.S01E02.1080p.WEB.mkv") };
        var job = LibraryJob.Guess(new LibraryLayout(output), Synthetic(Path.Combine(work.Path, "Stiahnute"), week1));
        Assert.True(job.ApplyMemory(memory, week1).Count == 0 && job.Series is null && !job.KindConfirmed, "nothing remembered yet: only the suggestion");
        memory.Remember(series, job.SeriesNamesOf(week1[0]).Select(n => n.Name), DateTime.UtcNow);

        // the next week, read again from the file: the title at once, the kind confirmed
        memory = new SeriesMemory(memory.File);
        var week2 = new[] { P("Novy tyzden", "vymysleny serial s01e03 720p.mkv") };
        job = LibraryJob.Guess(new LibraryLayout(output), Synthetic(Path.Combine(work.Path, "Novy tyzden"), week2));
        Assert.True(job.ApplyMemory(memory, week2) is [{ TmdbId: 4242 }] && job.Series == series && job.KindConfirmed, "napovedkyňa gives the remembered series: " + job.Series);

        // another series of the same name from another year is not given
        var remake = new[] { P("Remake", "Vymysleny Serial (2010) S02E01.mkv") };
        job = LibraryJob.Guess(new LibraryLayout(output), Synthetic(Path.Combine(work.Path, "Remake"), remake));
        Assert.True(job.ApplyMemory(memory, remake).Count == 0 && job.Series is null, "another year: no suggestion");

        // a folder sorted into TVSHOWS: by its folder's name, also when the files carry only a code
        var codes = new[] { P("Vstup", "TVSHOWS", "Vymyslena rieka", "VR01.mkv"), P("Vstup", "TVSHOWS", "Vymyslena rieka", "VR02.mkv") };
        var river = new TitleInfo(MediaKind.Series, "Vymyslená rieka", 2021, 777);
        memory.Remember(river, ["Vymyslena rieka"], DateTime.UtcNow);
        job = LibraryJob.Guess(new LibraryLayout(output), Synthetic(Path.Combine(work.Path, "Vstup"), codes));
        Assert.True(job.ApplyMemory(memory, codes).Count == 1 && codes.All(c => job.SeriesFor(c) == river), "the series of the TVSHOWS folder");

        // a name that now belongs to another series moves to it; two series for one batch give nothing; forgetting
        var other = new TitleInfo(MediaKind.Series, "Iný vymyslený seriál", 2025, 5151);
        memory.Remember(other, ["Vymysleny Serial"], DateTime.UtcNow);
        Assert.Equal(other, memory.Find([new NameGuess("Vymyslený   seriál", null, null)]), "the name belongs to the last series processed under it");
        Assert.Equal<TitleInfo?>(null, memory.Find([new NameGuess("vymysleny serial", null, null), new NameGuess("Vymyslena rieka", null, null)]), "two series: nothing");
        memory.Forget(other);
        Assert.True(memory.Find([new NameGuess("Vymysleny Serial", null, null)]) is null && new SeriesMemory(memory.File).Series is [{ Title.TmdbId: 777 }], "forgotten, also after a restart (the first series lost its only name)");
    }

    [Test]
    public void NapovedkynaRemembersFilmsToo()
    {
        // owner, 7. 11. 2026: a TMDB ID typed for a film is remembered – the next copy of the film gets it at once (names invented)
        using var work = new Work();
        string P(string root, params string[] parts)
        {
            var path = Path.GetFullPath(Path.Combine([work.Path, root, .. parts]));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
            return path;
        }

        var output = Path.Combine(work.Path, "OUTPUT");
        var memory = new SeriesMemory(Path.Combine(work.Path, "napovedkyna.json"));
        var film = new TitleInfo(MediaKind.Movie, "The Invented River", 2023, 123456, IncludeId: true);
        var first = new[] { P("Stiahnute", "Vymyslena.Rieka.2023.1080p.WEB.mkv") };
        var job = LibraryJob.Guess(new LibraryLayout(output), Synthetic(Path.Combine(work.Path, "Stiahnute"), first));
        Assert.True(job.ApplyMemory(memory, first).Count == 0 && !job.Movies.ContainsKey(first[0]), "nothing remembered yet");
        memory.Remember(film, [job.NameGuesses[first[0]].Name], DateTime.UtcNow);

        memory = new SeriesMemory(memory.File);
        var again = new[] { P("Znova", "Vymyslena Rieka (2023) 2160p.mkv") };
        job = LibraryJob.Guess(new LibraryLayout(output), Synthetic(Path.Combine(work.Path, "Znova"), again));
        Assert.True(job.ApplyMemory(memory, again) is [{ TmdbId: 123456 }] && job.Movies[again[0]] == film && job.ChosenTitles.Contains(again[0]),
            "the remembered film with its TMDB ID: " + job.TitleFor(again[0]));

        // a film of the same name and another year (a remake) is not given; a series of that name is not a film
        var remake = new[] { P("Remake", "Vymyslena Rieka (1990).mkv") };
        job = LibraryJob.Guess(new LibraryLayout(output), Synthetic(Path.Combine(work.Path, "Remake"), remake));
        Assert.True(job.ApplyMemory(memory, remake).Count == 0, "another year: no film");
        Assert.Equal<TitleInfo?>(null, memory.Find([new NameGuess("Vymyslena Rieka", 2023, null)]), "films are not series");

        // review 7. 11.: a name without a year names no film; a film without its TMDB ID is not remembered
        Assert.Equal<TitleInfo?>(null, memory.Find([new NameGuess("Vymyslena Rieka", null, null)], MediaKind.Movie), "no year: no film");
        memory.Remember(new TitleInfo(MediaKind.Movie, "Hadany film", 2020), ["Hadany film"], DateTime.UtcNow);
        Assert.Equal<TitleInfo?>(null, memory.Find([new NameGuess("Hadany film", 2020, null)], MediaKind.Movie), "a guessed film without an ID is not remembered");
    }

    [Test]
    public void ProcessedTitlesAreRegisteredExportedAndImported()
    {
        // owner, 7. 11. 2026: Spracované tituly – every film and episode written into a library (names invented)
        using var work = new Work();
        var root = Path.Combine(work.Path, "VYSTUP");
        string Lib(params string[] parts)
        {
            var path = Path.Combine([root, .. parts]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [1]);
            return path;
        }

        var register = new TitleRegister(Path.Combine(work.Path, "spracovane-tituly.json"));
        Assert.True(register.Record(Lib("TVSHOWS", "Vymyslený seriál (2019)", "Season 01", "Vymyslený seriál S01E04 - CZ FHD HEVC SMALL.mkv")), "an episode");
        Assert.True(register.Record(Lib("TVSHOWS", "Vymyslený seriál (2019)", "Season 02", "Vymyslený seriál S02E01-E02 - CZ FHD HEVC SMALL.mkv")), "a double episode");
        Assert.True(register.Record(Lib("MOVIES", "The Invented River (2023) [tmdbid-123456]", "The Invented River (2023) [tmdbid-123456] - EN FHD H264 BIG.mkv"),
            source: Path.Combine(work.Path, "ZDROJ", "Vymyslena.Rieka.2023.1080p.WEB.mkv")), "a film");
        Assert.True(register.Titles.Single(t => t.Kind == MediaKind.Movie).Names is ["Vymyslena Rieka"], "the other name its original carried");
        Assert.True(!register.Record(Path.Combine(work.Path, "ZDROJ", "film.mkv")), "a file outside a library is passed by");
        Assert.True(!register.Record(Path.Combine(root, "TVSHOWS", "Vymyslený seriál (2019)", "Season 01", "Vymyslený seriál S01E04 - CZ FHD HEVC SMALL.mkv"), when: DateTimeOffset.MinValue), "the same file again: no change");

        // the TMDB ID of the title as placed, also when its folder carries none – the entry known without it gets it
        Assert.True(register.Record(Lib("TVSHOWS", "Vymyslený seriál (2019)", "Season 02", "Vymyslený seriál S02E03 - CZ FHD HEVC SMALL.mkv"),
            new TitleInfo(MediaKind.Series, "Vymyslený seriál", 2019, 654321)), "an episode with the series' ID");

        var titles = new TitleRegister(Path.Combine(work.Path, "spracovane-tituly.json")).Titles;
        Assert.True(titles is [{ Name: "The Invented River", Year: 2023, TmdbId: 123456, Kind: MediaKind.Movie, Files: 1 }, { Name: "Vymyslený seriál", TmdbId: 654321, Kind: MediaKind.Series, Files: 3 } series] &&
                    series.Episodes.SequenceEqual(["S01E04", "S02E01-E02", "S02E03"]) && series.Seasons == "S01: 1, S02: 2",
            "kept after a restart: " + string.Join(" | ", titles.Select(t => $"{t.Display} {string.Join(",", t.Episodes)} {t.Files}")));

        // the Czech and English names from TMDB (asked once for each title with an ID)
        Assert.True(register.WithoutNames.Count == 2, "two titles with IDs wait for their names");
        register.SetNames(MediaKind.Movie, 123456, "Vymyslená rieka", "The Invented River");
        Assert.True(register.WithoutNames.Count == 1 && register.Titles.Single(t => t.Kind == MediaKind.Movie) is { CzechName: "Vymyslená rieka", EnglishName: "The Invented River" },
            "the film's names kept");

        // export (JSON, CSV) and import into another register: joined, never doubled
        var json = Path.Combine(work.Path, "export.json");
        var csv = Path.Combine(work.Path, "export.csv");
        register.Export(json);
        register.Export(csv);
        Assert.True(File.ReadAllText(csv).Contains("Vymyslený seriál (2019)", StringComparison.Ordinal) && File.ReadAllBytes(csv)[0] == 0xEF, "CSV for Excel (UTF-8 with its mark)");
        var other = new TitleRegister(Path.Combine(work.Path, "iny.json"));
        other.Record(Lib("TVSHOWS", "Vymyslený seriál (2019)", "Season 03", "Vymyslený seriál S03E01 - CZ FHD HEVC SMALL.mkv"));
        Assert.Equal(1, other.Import(json), "the film is new; the series (here without its ID, there with it) is joined");
        Assert.True(other.Titles.Single(t => t.Kind == MediaKind.Series) is { TmdbId: 654321 } joinedSeries &&
                    joinedSeries.Episodes.SequenceEqual(["S01E04", "S02E01-E02", "S02E03", "S03E01"]), "one series with all its episodes and its ID");
        Assert.Equal(0, other.Import(json), "imported again: nothing new");

        // review 7. 11.: the same title first without its ID, then with it – one entry with everything of both
        var joined = new TitleRegister(Path.Combine(work.Path, "joined.json"));
        joined.Record(Lib("TVSHOWS", "Iný vymyslený seriál (2020)", "Season 01", "Iný vymyslený seriál S01E01 - CZ HD H264 SMALL.mkv"));
        joined.Record(Lib("TVSHOWS", "Iný vymyslený seriál (2020)", "Season 01", "Iný vymyslený seriál S01E02 - CZ HD H264 SMALL.mkv"), new TitleInfo(MediaKind.Series, "Iný vymyslený seriál", 2020, 777));
        joined.Record(Lib("TVSHOWS", "Iný vymyslený seriál (2020)", "Season 01", "Iný vymyslený seriál S01E03 - CZ HD H264 SMALL.mkv"));
        Assert.True(joined.Titles is [{ TmdbId: 777, Files: 3, Episodes.Count: 3 }], "one entry under the ID – " + string.Join(" | ", joined.Titles.Select(t => $"{t.Display} {t.Files}")));
        joined.Unrecord(Path.Combine(root, "TVSHOWS", "Iný vymyslený seriál (2020)", "Season 01", "Iný vymyslený seriál S01E03 - CZ HD H264 SMALL.mkv"));
        Assert.True(joined.Titles is [{ Files: 2, Episodes.Count: 2 }], "a file put back (Vrátiť originály) leaves the register");

        // read from the output folders: what is there and not yet known
        var scanned = new TitleRegister(Path.Combine(work.Path, "scan.json"));
        Assert.Equal(8, scanned.Scan(new LibraryLayout(root).ResultFolders, t => t.Kind == MediaKind.Series && t.Year == 2019 ? t with { TmdbId = 654321 } : null), "eight files in the library");
        Assert.True(scanned.Titles.Count == 3 && scanned.Titles.Single(t => t.Name == "The Invented River").TmdbId == 123456 &&
                    scanned.Titles.Single(t => t.Name == "Vymyslený seriál") is { TmdbId: 654321, Episodes.Count: 4 }, "a film and two series, the IDs as known");
    }

    private static BatchAnalysis Synthetic(string folder, params string[] paths)
    {
        var group = new BatchGroup("x", 0);
        group.Files.AddRange(paths.Select(p => new MediaFile { Path = Path.GetFullPath(p) }));
        return new BatchAnalysis(Path.GetFullPath(folder), true, [group], [], []);
    }

    private static Task<IReadOnlyList<ProcessingResult>> RunAsync(string root, IReadOnlyList<BatchItem> items, ICollection<BatchProgress>? progress = null) =>
        RunAsync(root, items, progress is null ? null : new SyncProgress<BatchProgress>(progress.Add), null);

    private static async Task<IReadOnlyList<ProcessingResult>> RunAsync(string root, IReadOnlyList<BatchItem> items, IProgress<BatchProgress>? progress, BatchControl? control)
    {
        var processor = new FileProcessor(await TestData.RequireMkvToolNixAsync(), new ProcessRunner(), new NoRecycleBin(), Path.Combine(root, "_journal"))
        {
            FindFfmpeg = _ => Task.FromResult(Ffmpeg() ?? "ffmpeg"),
        };
        return await BatchRunner.RunAsync(items, processor, new OutputOptions(OriginalHandling.Keep), progress, control);
    }

    private static string? Ffmpeg() => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        .Select(d => Path.Combine(d, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg")).FirstOrDefault(File.Exists);

    private static async Task PropEditAsync(string file, params string[] arguments) =>
        await new ProcessRunner().RunAsync(new ProcessRequest((await TestData.RequireMkvToolNixAsync()).ToolPath(MkvToolNixTool.MkvPropEdit), [file, .. arguments]));

    private static async Task MergeAsync(string output, params string[] arguments) =>
        await new ProcessRunner().RunAsync(new ProcessRequest((await TestData.RequireMkvToolNixAsync()).ToolPath(MkvToolNixTool.MkvMerge), ["-o", output, .. arguments]));

    private sealed class Work : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("universum-batch-");

        // the analysed folder's own name counts (a "Season 2" folder may be analysed): never the random temporary name
        // ("universum-batch-s54k…" read as season 54 made a test fail now and then)
        public Work() => Directory.CreateDirectory(Path);

        public string Path => System.IO.Path.Combine(_directory.FullName, "Práca");

        public void Dispose() => _directory.Delete(recursive: true);
    }

    private sealed class RecordingRecycleBin(string folder) : IRecycleBin
    {
        public List<string> Recycled { get; } = [];

        public string? CannotRecycle(string path) => null;

        public void MoveToRecycleBin(string path)
        {
            Directory.CreateDirectory(folder);
            File.Move(path, Path.Combine(folder, Recycled.Count + "-" + Path.GetFileName(path)));
            Recycled.Add(path);
        }
    }

    private sealed class NoRecycleBin : IRecycleBin
    {
        public string? CannotRecycle(string path) => "no recycle bin in tests";

        public void MoveToRecycleBin(string path) => throw new IOException("no recycle bin in tests");
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}

using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Universum.App.Localization;
using Universum.Core.Batch;
using Universum.Core.IO;
using Universum.Core.Library;
using Universum.Core.Media;
using Universum.Core.MkvToolNix;
using Universum.Core.Speech;
using Universum.Platform.Windows;

namespace Universum.App.Pages;

/// <summary>
/// Prehľad (owner, 9. 12. 2026 – "Analyzovať → Prijímam a spustiť → Overiť výsledok"): the main window of Hromadné
/// spracovanie. What UNIVERSUM decided surely (A), what it chose as the most probable (⚠ – taken by Prijímam) and what
/// waits for the user; Podrobnosti is the window as it was. Every decision can be changed there.
/// </summary>
public sealed partial class BatchPageViewModel
{
    private bool _showDetails;
    private string _overviewHeadline = "";
    private string _overviewDetail = "";
    private string _acceptRunText = "";
    private string? _playedWave;

    // TEST: staré rozloženie (owner, 9. 12. 2026: "ak sa to osvedčí, odstránim staré rozloženie") – the window as it was,
    // chosen in Nastavenia while the new layout is tried. To remove it: this property, AppSettings.OldBatchLayout and every
    // place marked "TEST: staré rozloženie" (search for it).
    public bool OldLayout => _services.Settings.OldBatchLayout;

    /// <summary>Prehľad is shown (the new layout with Podrobnosti closed).</summary>
    public bool ShowOverview => !OldLayout && !_showDetails;

    /// <summary>The window as it was: Podrobnosti (or the old layout).</summary>
    public bool ShowDetailsArea => !ShowOverview;

    /// <summary>The template, the originals and the title under the tables (with Podrobnosti only).</summary>
    public bool ShowPanelsHere => ShowDetailsArea && ShowPanels;

    /// <summary>The line saying the settings under the tables are hidden (with Podrobnosti only).</summary>
    public bool ShowsHiddenPanelsNote => ShowDetailsArea && !ShowPanels;

    /// <summary>The button Podrobnosti / Prehľad (the new layout only).</summary>
    public bool CanSwitchView => !OldLayout;

    public string SwitchViewText => _showDetails ? Loc.T("◂ Prehľad") : Loc.T("Podrobnosti ▸");

    /// <summary>Podrobnosti – the window as it was – instead of Prehľad.</summary>
    public bool ShowDetails
    {
        get => _showDetails;
        set
        {
            if (SetProperty(ref _showDetails, value))
            {
                OnLayoutChanged();
            }
        }
    }

    /// <summary>The layout chosen in Nastavenia changed (TEST: staré rozloženie), or Podrobnosti opened or closed.</summary>
    public void OnLayoutChanged()
    {
        OnPropertyChanged(nameof(OldLayout));
        OnPropertyChanged(nameof(ShowOverview));
        OnPropertyChanged(nameof(ShowDetailsArea));
        OnPropertyChanged(nameof(ShowPanelsHere));
        OnPropertyChanged(nameof(ShowsHiddenPanelsNote));
        OnPropertyChanged(nameof(CanSwitchView));
        OnPropertyChanged(nameof(SwitchViewText));
    }

    /// <summary>⚠ the most probable – chosen already, taken by Prijímam (alike decisions of several files in one card).</summary>
    public ObservableCollection<OverviewCard> ProbableCards { get; } = [];

    /// <summary>Nothing can be chosen – these files wait for the user (the others are processed).</summary>
    public ObservableCollection<OverviewCard> WaitingCards { get; } = [];

    /// <summary>A – decided surely by UNIVERSUM.</summary>
    public ObservableCollection<OverviewCard> SureCards { get; } = [];

    public bool HasOverview => _items.Count > 0;

    public bool HasProbable => ProbableCards.Count > 0;

    public bool HasWaiting => WaitingCards.Count > 0;

    public bool HasSure => SureCards.Count > 0;

    public string ProbableHeader => Loc.F("⚠ Najpravdepodobnejšie – už vybrané, prijme ich Prijímam ({0})", ProbableCards.Sum(c => c.Count));

    public string WaitingHeader => Loc.F("Čaká na vás – nedá sa vybrať nič ({0})", WaitingCards.Sum(c => c.Count));

    public string SureHeader => Loc.F("Rozhodlo isto ({0})", SureCards.Sum(c => c.Count));

    /// <summary>"✔ UNIVERSUM rozhodlo všetko – 12 súborov", or how many wait.</summary>
    public string OverviewHeadline
    {
        get => _overviewHeadline;
        private set => SetProperty(ref _overviewHeadline, value);
    }

    public string OverviewDetail
    {
        get => _overviewDetail;
        private set => SetProperty(ref _overviewDetail, value);
    }

    /// <summary>"Prijímam a spustiť (12)".</summary>
    public string AcceptRunText
    {
        get => _acceptRunText;
        private set => SetProperty(ref _acceptRunText, value);
    }

    /// <summary>Prijímam a spustiť: everything most probable taken, then the run starts (files that wait stay).</summary>
    public AsyncRelayCommand AcceptAndRunCommand => _acceptAndRun ??= new AsyncRelayCommand(AcceptAndRunAsync, CanAccept);

    /// <summary>Prijímam without starting (for MEGA or to look at the result first).</summary>
    public RelayCommand AcceptAllCommand => _acceptAll ??= new RelayCommand(() => AcceptMostProbable(), CanAccept);

    public RelayCommand SwitchViewCommand => _switchView ??= new RelayCommand(() => ShowDetails = !ShowDetails);

    /// <summary>▶ 15 s of the speech the language was told by.</summary>
    public AsyncRelayCommand<OverviewCard> PlayCommand => _play ??= new AsyncRelayCommand<OverviewCard>(PlayAsync);

    /// <summary>▶ titulky: a few lines of the subtitles the language was told by.</summary>
    public AsyncRelayCommand<OverviewCard> SubtitlesSampleCommand => _subtitlesSample ??= new AsyncRelayCommand<OverviewCard>(ShowSubtitlesAsync);

    /// <summary>Zmeniť: Podrobnosti open at the group of the card.</summary>
    public RelayCommand<OverviewCard> ChangeCommand => _change ??= new RelayCommand<OverviewCard>(Change);

    private AsyncRelayCommand? _acceptAndRun;
    private RelayCommand? _acceptAll;
    private RelayCommand? _switchView;
    private AsyncRelayCommand<OverviewCard>? _play;
    private AsyncRelayCommand<OverviewCard>? _subtitlesSample;
    private RelayCommand<OverviewCard>? _change;

    private bool CanAccept() => !Busy && !IsRunning && _subtitleReading is null && !_ranSinceAnalysis && !_needsAnalysis && _items.Count > 0;

    private async Task AcceptAndRunAsync()
    {
        AcceptMostProbable();
        if (RunCommand.CanExecute(null))
        {
            await RunCommand.ExecuteAsync(null);
        }
    }

    /// <summary>
    /// "Prijímam" (owner, 9. 12. 2026): the most probable is taken for every file – titles, kinds, episode numbers, languages,
    /// the larger picture, files processed anyway; what was chosen by the user stays. How many decisions were taken.
    /// </summary>
    public int AcceptMostProbable()
    {
        if (_analysis is null)
        {
            return 0;
        }

        // Overiť výsledok lists them after the run
        RememberProbable();
        var taken = _library?.AcceptMostProbable([.. _analysis.Groups.SelectMany(g => g.Files).Select(f => f.Path)]) ?? 0;
        Replan();
        // with the titles and episodes taken, the questions of the episodes come (TMDB does not know one, the same twice)
        for (var round = 0; round < 2; round++)
        {
            var more = BatchPlanner.AcceptMostProbable(_items);
            if (more == 0)
            {
                break;
            }

            taken += more;
            Replan();
        }

        var waiting = _items.Count(i => i.Status == BatchStatus.NeedsReview);
        RunState = Loc.F("Prijaté najpravdepodobnejšie: {0}.", taken) + (waiting > 0 ? " " + Loc.F("Na vás čaká: {0} – nedá sa pri nich vybrať nič.", waiting) : "");
        return taken;
    }

    // Prehľad made again with the plan
    private void RefreshOverview()
    {
        var entries = _analysis is null ? [] : BatchOverview.Of(_items, _library);
        Fill(ProbableCards, entries.Where(e => e.State == OverviewState.Probable));
        Fill(WaitingCards, entries.Where(e => e.State == OverviewState.Waiting));
        Fill(SureCards, entries.Where(e => e.State == OverviewState.Sure));

        var considered = _items.Where(i => i.Status != BatchStatus.Unchanged && i.AlreadyInLibraryAt is null &&
                                           i.Reasons.All(r => r.Kind is not (ReviewReasonKind.ExtraFile or ReviewReasonKind.InMegaBatch))).ToList();
        var waiting = BatchOverview.Waiting(entries).Count;
        var ready = considered.Count - waiting;
        var probableFiles = entries.Where(e => e.State == OverviewState.Probable).Select(e => e.Item).Distinct().Count();
        OverviewHeadline = considered.Count == 0 ? (_items.Count > 0 ? Loc.T("Nič na spracovanie – všetko je už v knižnici.") : "")
            : waiting == 0 ? Loc.F("✔ UNIVERSUM rozhodlo všetko – {0}", Texts.Count(considered.Count, Loc.T("súbor"), Loc.T("súbory"), Loc.T("súborov")))
            : Loc.F("UNIVERSUM rozhodlo {0} z {1} súborov – {2} čaká na vás", ready, considered.Count, waiting);
        OverviewDetail = considered.Count == 0 ? ""
            : (probableFiles > 0
                  ? Loc.F("Pri {0} je vybrané najpravdepodobnejšie (⚠) – prijme ho Prijímam a spustiť; zmeniť ho môžete pri karte alebo v Podrobnostiach.", Texts.Count(probableFiles, Loc.T("súbore"), Loc.T("súboroch"), Loc.T("súboroch")))
                  : Loc.T("Všetko je isté.")) +
              (waiting > 0 ? " " + Loc.T("Súbory, ktoré čakajú, sa nespracujú – ostatné áno.") : "");
        AcceptRunText = Loc.F("Prijímam a spustiť ({0})", ready);
        OnPropertyChanged(nameof(HasOverview));
        OnPropertyChanged(nameof(HasProbable));
        OnPropertyChanged(nameof(HasWaiting));
        OnPropertyChanged(nameof(HasSure));
        OnPropertyChanged(nameof(ProbableHeader));
        OnPropertyChanged(nameof(WaitingHeader));
        OnPropertyChanged(nameof(SureHeader));
        _acceptAndRun?.NotifyCanExecuteChanged();
        _acceptAll?.NotifyCanExecuteChanged();
    }

    // alike decisions of several files in one card, in the order of the groups
    private static void Fill(ObservableCollection<OverviewCard> cards, IEnumerable<OverviewEntry> entries)
    {
        cards.Clear();
        foreach (var alike in entries.GroupBy(e => (Text: OverviewTexts.Text(e), Why: OverviewTexts.Why(e))))
        {
            cards.Add(new OverviewCard(alike.Key.Text, alike.Key.Why, [.. alike]));
        }
    }

    private async Task PlayAsync(OverviewCard? card)
    {
        if (card is null || card.Entries.FirstOrDefault(e => e.Slot is { Type: TrackType.Audio }) is not { Slot: { } key } entry)
        {
            return;
        }

        var file = entry.Item.File;
        var track = SlotKey.Of(file).First(x => x.Key == key).Track;
        // where the speech was heard in the language; else the middle of the film
        var at = entry.Evidence?.HeardAt ?? entry.Item.Group.FileSuggestion(file.Path, key)?.HeardAt ??
                 (file.Duration is { } length ? TimeSpan.FromSeconds(Math.Floor(length.TotalSeconds / 2)) : TimeSpan.Zero);
        try
        {
            card.State = Loc.T("Pripravujem 15 s…");
            var tools = await _services.SpeechAsync();
            var ordinal = await _services.AudioOrdinalAsync(file.Path, track, key.Ordinal);
            var folder = Path.Combine(Path.GetTempPath(), "UNIVERSUM");
            Directory.CreateDirectory(folder);
            var wave = Path.Combine(folder, "prehlad-" + Guid.NewGuid().ToString("N") + ".wav");
            await _services.Runner.RunAsync(new Core.Processes.ProcessRequest(tools.Ffmpeg, SpokenLanguage.CutArguments(file.Path, ordinal, at, wave)));
            WaveSound.Stop();
            ForgetPlayed();
            _playedWave = wave;
            card.State = WaveSound.Play(wave)
                ? Loc.F("▶ {0} – {1} od {2}", Path.GetFileName(file.Path), Texts.Slot(key), at.ToString(@"hh\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture))
                : Loc.T("Zvuk sa nepodarilo prehrať.");
        }
        catch (Exception ex) when (ex is SpeechException or IOException or UnauthorizedAccessException or Core.Processes.ProcessStartException or TimeoutException)
        {
            card.State = ex.Message;
        }
    }

    // the piece played before is not needed any more
    private void ForgetPlayed()
    {
        if (_playedWave is { } old)
        {
            try
            {
                File.Delete(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // a temporary file left behind is harmless
            }
        }

        _playedWave = null;
    }

    private async Task ShowSubtitlesAsync(OverviewCard? card)
    {
        if (card is null || card.Entries.FirstOrDefault(e => e.Slot is { Type: TrackType.Subtitles }) is not { Slot: { } key } entry ||
            _services.CurrentMkvToolNix is not { } installation)
        {
            return;
        }

        var file = entry.Item.File;
        var track = SlotKey.Of(file).First(x => x.Key == key).Track;
        try
        {
            card.State = Loc.T("Čítam titulky…");
            string? ffmpeg;
            try
            {
                ffmpeg = (await _services.SpeechAsync()).Ffmpeg;
            }
            catch (Exception ex) when (ex is SpeechException or IOException or UnauthorizedAccessException)
            {
                ffmpeg = null;
            }

            var texts = await SubtitleText.SampleAsync(installation, _services.Runner, ffmpeg, file, [track]);
            var lines = texts.GetValueOrDefault(track.Id)?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
            card.Sample = lines.Length == 0 ? Loc.T("Titulky sa nepodarilo prečítať (obrázkové titulky sa čítať nedajú).") : string.Join("\n", lines.Take(8));
            card.State = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Core.Processes.ProcessStartException or TimeoutException or MkvToolNixException)
        {
            card.State = ex.Message;
        }
    }

    private void Change(OverviewCard? card)
    {
        if (card is null || card.Entries.FirstOrDefault() is not { } entry)
        {
            return;
        }

        if (Groups.FirstOrDefault(g => g.Group == entry.Item.Group) is { } row)
        {
            SelectedGroup = row;
            if (FileRows.FirstOrDefault(f => Paths.Same(f.Item.File.Path, entry.Item.File.Path)) is { } file)
            {
                SelectFiles([file]);
            }
        }

        ShowDetails = true;
    }
}

/// <summary>One card of Prehľad: a decision alike for one or more files.</summary>
public sealed class OverviewCard(string text, string why, IReadOnlyList<OverviewEntry> entries) : ObservableObject
{
    private string _state = "";
    private string _sample = "";

    public string Text { get; } = text;

    public string Why { get; } = why;

    public IReadOnlyList<OverviewEntry> Entries { get; } = entries;

    /// <summary>How many files.</summary>
    public int Count => Entries.Select(e => e.Item.File.Path).Distinct(Paths.Comparer).Count();

    /// <summary>"Vymyslený film.mkv" or "12 súborov".</summary>
    public string Files => Count == 1 ? Path.GetFileName(Entries[0].Item.File.Path) : Texts.Count(Count, Loc.T("súbor"), Loc.T("súbory"), Loc.T("súborov"));

    /// <summary>The names of the files (the tooltip).</summary>
    public string FileList => string.Join("\n", Entries.Select(e => Path.GetFileName(e.Item.File.Path)).Distinct().Take(40)) + (Count > 40 ? "\n…" : "");

    /// <summary>▶ 15 s of speech: the language of a sound.</summary>
    public bool CanPlay => Entries[0] is { Topic: OverviewTopic.Language or OverviewTopic.LanguageUnknown, Slot.Type: TrackType.Audio };

    /// <summary>▶ titulky: the language of text subtitles.</summary>
    public bool CanShowSubtitles => Entries[0] is { Topic: OverviewTopic.Language or OverviewTopic.LanguageUnknown, Slot.Type: TrackType.Subtitles } entry &&
                                    SlotKey.Of(entry.Item.File).FirstOrDefault(x => x.Key == entry.Slot).Track?.IsTextSubtitles == true;

    /// <summary>What ▶ does now ("▶ … od 00:12:00"), or an error.</summary>
    public string State
    {
        get => _state;
        set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(HasState));
            }
        }
    }

    public bool HasState => _state.Length > 0;

    /// <summary>A few lines of the subtitles (▶ titulky).</summary>
    public string Sample
    {
        get => _sample;
        set
        {
            if (SetProperty(ref _sample, value))
            {
                OnPropertyChanged(nameof(HasSample));
            }
        }
    }

    public bool HasSample => _sample.Length > 0;
}

/// <summary>The words of Prehľad (owner, 9. 12. 2026).</summary>
internal static class OverviewTexts
{
    public static string Text(OverviewEntry entry) => entry.Topic switch
    {
        OverviewTopic.Language => $"{Texts.Slot(entry.Slot!.Value)}: {Texts.Language(entry.Evidence!.Language)}",
        OverviewTopic.LanguageUnknown => Loc.F("{0}: jazyk sa nedá určiť", Texts.Slot(entry.Slot!.Value)),
        OverviewTopic.Pictures => Loc.F("Obraz: ponechá sa väčší ({0})", entry.Detail ?? "?"),
        OverviewTopic.NoAudio => Loc.T("Bez zvuku – spracuje sa, ako je"),
        OverviewTopic.MissingTrack => Loc.F("Chýba stopa zo šablóny ({0}) – spracuje sa bez nej", entry.Detail ?? "?"),
        OverviewTopic.DuplicateEpisode => Loc.F("Rovnaká epizóda ako {0} – obe, druhá s číslom verzie", entry.Detail ?? "?"),
        OverviewTopic.UnknownEpisode => Loc.T("TMDB epizódu nepozná – spracuje sa podľa mena"),
        OverviewTopic.OtherSeries => Loc.F("Iný seriál v priečinku ({0}) – spracuje sa podľa mena", entry.Detail ?? "?"),
        OverviewTopic.EpisodeAmongFilms => Loc.T("Epizóda medzi filmami – spracuje sa ako film"),
        OverviewTopic.Kind => Loc.F("Druh: {0}", Kind(entry.Kind)),
        OverviewTopic.NotSorted => Loc.F("Mimo MOVIES a TVSHOWS – ako {0}", Kind(entry.Kind)),
        OverviewTopic.Title => Loc.F("Názov: {0}", entry.Detail ?? "?"),
        OverviewTopic.TitleMissing => Loc.T("Názov sa nenašiel") + (entry.Detail is { } why ? $" ({why})" : ""),
        OverviewTopic.Episode => Loc.F("Epizóda: {0}", entry.Detail ?? "?"),
        OverviewTopic.EpisodeMissing => Loc.T("Číslo epizódy chýba"),
        OverviewTopic.Season => Loc.F("Season 00 alebo bežná séria: {0}", entry.Detail ?? "?"),
        OverviewTopic.Extra => Loc.T("Doplnok (trailer, sample…) – nespracuje sa"),
        OverviewTopic.PathTooLong => Loc.T("Cesta v knižnici by bola príliš dlhá"),
        OverviewTopic.InMegaBatch => Loc.F("V dávke MEGA {0} – zapíše ju MEGA", entry.Detail ?? ""),
        _ => entry.Topic.ToString(),
    };

    public static string Why(OverviewEntry entry) => entry.Topic switch
    {
        OverviewTopic.Language => Evidence(entry.Evidence!),
        OverviewTopic.LanguageUnknown => Loc.T("nič ho neprezradilo – vyberte ho v Podrobnostiach (▶ si ho vypočujete)"),
        OverviewTopic.Pictures => Loc.T("súbor má viac obrazov (dva filmy?) – druhý sa vynechá"),
        OverviewTopic.Kind => Loc.T("odhadnuté z mien súborov"),
        OverviewTopic.NotSorted => Loc.T("najpravdepodobnejší druh podľa mena"),
        OverviewTopic.Title => entry.Kind == MediaKind.Series ? Loc.T("najlepšia zhoda – TMDB alebo názov priečinka") : Loc.T("najlepšia zhoda – TMDB alebo meno súboru"),
        OverviewTopic.TitleMissing => Loc.T("napíšte ho v Podrobnostiach – Názov (rok) alebo TMDB ID"),
        OverviewTopic.Episode => Loc.T("podľa mena súboru alebo poradia"),
        OverviewTopic.EpisodeMissing => Loc.T("zadajte ho v Podrobnostiach pri súbore"),
        OverviewTopic.Season => Loc.T("podľa mena a priečinka"),
        OverviewTopic.PathTooLong => Loc.T("skráťte doplnok k názvu v Podrobnostiach"),
        _ => "",
    };

    private static string Kind(MediaKind? kind) => kind == MediaKind.Series ? Loc.T("seriál") : Loc.T("film");

    // what told the language
    private static string Evidence(LanguageEvidence evidence)
    {
        var how = (evidence.Source, evidence.IsUsable) switch
        {
            (EvidenceSource.Speech, true) => Loc.T("podľa reči – isté"),
            (EvidenceSource.Speech, false) => Loc.T("podľa reči – najpravdepodobnejšie"),
            (EvidenceSource.SpeechCheck, _) => Loc.T("opravené podľa reči"),
            (EvidenceSource.SubtitleText or EvidenceSource.SubtitleAnalysis, true) => Loc.T("podľa textu titulkov – isté"),
            (EvidenceSource.SubtitleText or EvidenceSource.SubtitleAnalysis, false) => Loc.T("podľa textu titulkov – najpravdepodobnejšie"),
            (EvidenceSource.Similarity, _) => Loc.T("podľa podobnej stopy"),
            _ => Texts.Evidence(evidence),
        };
        return evidence.Detail is { Length: > 0 } detail ? $"{how} ({detail})" : how;
    }
}

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Universum.App.Localization;
using Universum.Core.Library;
using Universum.Core.Library.Tmdb;

namespace Universum.App.Pages;

/// <summary>
/// A title of the Zásobník TMDB as a list shows it: "Vymyslený film (2026) · film"; the first film after the series is
/// set apart by a line (owner, 14. 11. 2026: the series first, then the films). A class, not a record (29. 11. 2026): a list
/// refreshed must not find the title chosen before as "the same" row and choose it again.
/// </summary>
public sealed class TmdbTrayRow(TmdbTrayEntry entry, int posters = 0, bool startsFilms = false)
{
    public TmdbTrayEntry Entry { get; } = entry;

    public int Posters { get; } = posters;

    public bool StartsFilms { get; } = startsFilms;

    public string Label => Entry.Display + " · " + (Entry.Kind == MediaKind.Series ? Loc.T("seriál") : Loc.T("film")) +
                           (Posters > 0 ? " · " + Loc.F("plagáty: {0}", Posters) : "");

    public string ToolTip => Entry.Address.AbsoluteUri;
}

/// <summary>
/// The choice from the Zásobník TMDB beside a title field (owner, 8. 11. 2026: one click instead of copying the TMDB ID
/// from the browser): the titles gathered – the series by the alphabet, then the films; a title chosen is handed to the page (which fills its field
/// and loads the title), then the choice is empty again. "Z prehliadača" reads the open browser windows.
/// </summary>
public sealed class TmdbTrayChoice : ObservableObject
{
    private readonly AppServices _services;
    private readonly Func<TmdbTrayEntry, Task> _chosen;
    private string _note = "";
    private bool _refreshing;

    public TmdbTrayChoice(AppServices services, Func<TmdbTrayEntry, Task> chosen)
    {
        _services = services;
        _chosen = chosen;
        services.TmdbTray.Changed += () =>
        {
            // owner, 29. 11. 2026: a title added in the browser chose the title chosen before once more (the box found it in
            // the new list) – Hromadné gave its films that title again; what the box chooses while its list is refreshed is ignored
            _refreshing = true;
            try
            {
                OnPropertyChanged(nameof(Rows));
                OnPropertyChanged(nameof(HasRows));
            }
            finally
            {
                _refreshing = false;
            }
        };
        ReadBrowserCommand = new AsyncRelayCommand(ReadBrowserAsync);
    }

    /// <summary>The series by the alphabet, then the films by the alphabet (owner, 14. 11. 2026).</summary>
    public IReadOnlyList<TmdbTrayRow> Rows
    {
        get
        {
            var entries = _services.TmdbTray.Entries;
            return [.. entries.Select((e, at) => new TmdbTrayRow(e, _services.TmdbTray.PostersOf(e.Kind, e.Id).Count,
                at > 0 && e.Kind != MediaKind.Series && entries[at - 1].Kind == MediaKind.Series))];
        }
    }

    public bool HasRows => _services.TmdbTray.Entries.Count > 0;

    /// <summary>Always empty: choosing a title hands it over.</summary>
    public TmdbTrayRow? Selected
    {
        get => null;
        set
        {
            if (value is not null && !_refreshing)
            {
                BackgroundWork.Run(_chosen(value.Entry));
            }

            // owner, 8. 11. 2026: the title chosen stayed in the box over its caption – WPF ignores a change told while it
            // is still selecting, so the box is emptied right after
            OnPropertyChanged();
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => OnPropertyChanged(nameof(Selected)), System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    /// <summary>Reads the films and series open in the browser windows into the tray.</summary>
    public AsyncRelayCommand ReadBrowserCommand { get; }

    /// <summary>
    /// The button Z prehliadača is shown – nowhere since 21. 11. 2026 (owner: it did not prove practical; the reading of the
    /// browser stays in the program, to be shown again by this when it is wanted).
    /// </summary>
    public bool ShowsBrowser { get; init; }

    /// <summary>What reading the browser found ("3 nové, 1 treba overiť").</summary>
    public string Note { get => _note; private set => SetProperty(ref _note, value); }

    public string ToolTip => Loc.T("Zásobník TMDB – filmy a seriály z prehliadača (skript UNIVERSUM alebo záložka Do UNIVERSUM). Výber vyplní titul a načíta ho.");

    private async Task ReadBrowserAsync() => Note = await _services.TmdbTray.ReadBrowserAsync();
}

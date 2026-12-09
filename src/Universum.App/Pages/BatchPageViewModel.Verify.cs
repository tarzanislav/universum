using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Universum.App.Localization;
using Universum.Core.Batch;
using Universum.Core.Execution;
using Universum.Core.IO;

namespace Universum.App.Pages;

/// <summary>
/// Overiť výsledok (owner, 9. 12. 2026 – "na súbore si viem overiť jazyk a titulky"): after a run, the files written with
/// a most probable decision (⚠) – ▶ opens the result in UNIVERSUM's player (sound tracks, subtitles), Opraviť corrects it:
/// Revízia from the original (the decision changed in Podrobnosti), or Editácia hlavičky of the result when the original
/// is gone.
/// </summary>
public sealed partial class BatchPageViewModel
{
    // the most probable decisions taken, by the original (what Overiť výsledok lists after the run)
    private readonly Dictionary<string, List<string>> _probableTaken = new(Paths.Comparer);

    /// <summary>The results written with a most probable decision (⚠).</summary>
    public ObservableCollection<VerifyCard> VerifyCards { get; } = [];

    public bool HasVerify => VerifyCards.Count > 0;

    public string VerifyHeader => Loc.F("Overiť výsledok – zapísané s najpravdepodobnejším rozhodnutím ({0})", VerifyCards.Count);

    /// <summary>A file of the library opened in Editácia hlavičky (set by the main window).</summary>
    public Func<string, Task>? OpenInHeaderEditor { get; set; }

    /// <summary>▶ the result in UNIVERSUM's player.</summary>
    public RelayCommand<VerifyCard> PreviewResultCommand => _previewResult ??= new RelayCommand<VerifyCard>(PreviewResult);

    /// <summary>Opraviť: Revízia from the original, or Editácia hlavičky of the result.</summary>
    public AsyncRelayCommand<VerifyCard> FixCommand => _fix ??= new AsyncRelayCommand<VerifyCard>(FixAsync);

    private RelayCommand<VerifyCard>? _previewResult;
    private AsyncRelayCommand<VerifyCard>? _fix;

    // what is most probable now is remembered before it is taken (Prijímam) or used by itself (Plné)
    private void RememberProbable()
    {
        foreach (var entry in BatchOverview.Of(_items, _library).Where(e => e.State == OverviewState.Probable))
        {
            if (!_probableTaken.TryGetValue(entry.Item.File.Path, out var texts))
            {
                _probableTaken[entry.Item.File.Path] = texts = [];
            }

            var text = OverviewTexts.Text(entry);
            if (!texts.Contains(text))
            {
                texts.Add(text);
            }
        }
    }

    // after a run: the results written with a most probable decision
    private void ShowWhatToVerify()
    {
        VerifyCards.Clear();
        foreach (var result in _results.Where(r => r.Status == ProcessingStatus.Done && r.OutputPath is not null))
        {
            if (_probableTaken.TryGetValue(result.SourcePath, out var texts))
            {
                VerifyCards.Add(new VerifyCard(result.SourcePath, result.OutputPath!, string.Join(" · ", texts)));
            }
        }

        _probableTaken.Clear();
        OnPropertyChanged(nameof(HasVerify));
        OnPropertyChanged(nameof(VerifyHeader));
    }

    private void ForgetWhatToVerify()
    {
        VerifyCards.Clear();
        OnPropertyChanged(nameof(HasVerify));
        OnPropertyChanged(nameof(VerifyHeader));
    }

    private void PreviewResult(VerifyCard? card)
    {
        if (card is null || !File.Exists(card.Result))
        {
            RunState = Loc.T("Výsledok už na svojom mieste nie je.");
            return;
        }

        new PreviewWindow(new PreviewViewModel(_services, card.Result)) { Owner = System.Windows.Application.Current.MainWindow }.Show();
    }

    private async Task FixAsync(VerifyCard? card)
    {
        if (card is null || IsRunning || Busy)
        {
            return;
        }

        if (!File.Exists(card.Source))
        {
            // the original is gone (Kôš, superrýchle): the result itself is corrected
            if (OpenInHeaderEditor is { } open && File.Exists(card.Result))
            {
                await open(card.Result);
            }

            return;
        }

        // Revízia: the original is written again with the decision changed in Podrobnosti; the new version is verified, then
        // the result before goes to the Recycle Bin
        if (_ranSinceAnalysis || _needsAnalysis || _analysis?.Groups.Any(g => g.Files.Any(f => Paths.Same(f.Path, card.Source))) != true)
        {
            await AnalyzeAsync();
        }

        SetRevision(card.Source, true);
        if (Groups.FirstOrDefault(g => g.Group.Files.Any(f => Paths.Same(f.Path, card.Source))) is { } row)
        {
            SelectedGroup = row;
            if (FileRows.FirstOrDefault(f => Paths.Same(f.Item.File.Path, card.Source)) is { } file)
            {
                SelectFiles([file]);
            }
        }

        ShowDetails = true;
        RunState = Loc.F("{0}: zmeňte rozhodnutie v Podrobnostiach a dajte Spustiť – revízia zapíše novú verziu, overí ju a doterajší výsledok pôjde do Koša.",
            Path.GetFileName(card.Source));
    }
}

/// <summary>A result of the run written with a most probable decision (Overiť výsledok).</summary>
public sealed class VerifyCard(string source, string result, string decisions) : ObservableObject
{
    public string Source { get; } = source;

    public string Result { get; } = result;

    /// <summary>The name of the result.</summary>
    public string Text => Path.GetFileName(Result);

    /// <summary>The most probable decisions it was written with.</summary>
    public string Why { get; } = decisions;
}

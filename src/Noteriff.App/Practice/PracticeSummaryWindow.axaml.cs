using Avalonia.Controls;
using Avalonia.Interactivity;
using static Noteriff.App.Localization.UiText;

namespace Noteriff.App.Practice;

internal sealed partial class PracticeSummaryWindow : Window
{
    private readonly (int First, int Last)? _suggestion;

    internal PracticeSummaryWindow(PracticePassResult result, bool timed, PracticeAttempt? previous = null)
    {
        InitializeComponent();
        var mode = T(timed ? "PlayInTempo" : "WaitForNote");
        PassTitle.Text = T(result.IsComplete ? "CompletedPracticePass" : "PartialPracticePass", result.Number, mode);
        if (previous is not null)
        {
            PreviousResult.IsVisible = true;
            var accepted = result.Measures.Sum(measure => measure.Accepted);
            PreviousResult.Text = T("PreviousPracticeResult", previous.Accepted, previous.Accepted + previous.Missed, accepted);
        }
        Measures.ItemsSource = result.Measures;
        _suggestion = result.SuggestedRange();
        if (_suggestion is { } suggestion)
        {
            RecommendedRepeatButton.Content = T("RepeatWeakRange", suggestion.First + 1, suggestion.Last + 1);
            RecommendedRepeatButton.IsVisible = true;
        }
        Measures.SelectionChanged += (_, _) => UpdateRepeatButton();
        Measures.SelectedItem = result.Measures.MaxBy(measure => measure.Missed);
        UpdateRepeatButton();
    }

    private (int First, int Last)? SelectedRange()
    {
        var measures = Measures.SelectedItems?.OfType<PracticeMeasureResult>().Select(row => row.Measure).ToArray();
        return measures is { Length: > 0 } ? (measures.Min(), measures.Max()) : null;
    }

    private void UpdateRepeatButton()
    {
        var range = SelectedRange();
        RepeatButton.IsEnabled = range is not null;
        RepeatButton.Content = range switch
        {
            { } selection when selection.First == selection.Last => T("RepeatSelectedMeasure", selection.First + 1),
            { } selection => T("RepeatSelectedRange", selection.First + 1, selection.Last + 1),
            _ => T("RepeatMeasures")
        };
    }

    private void CloseClicked(object? sender, RoutedEventArgs args) => Close();
    private void RepeatSuggestedClicked(object? sender, RoutedEventArgs args)
    {
        if (_suggestion is { } range)
            Close(range);
    }

    private void RepeatClicked(object? sender, RoutedEventArgs args)
    {
        if (SelectedRange() is { } range)
            Close(range);
    }
}

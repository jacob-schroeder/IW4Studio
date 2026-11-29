using Avalonia.Controls;
using Avalonia.Interactivity;
using IW4.Radiant.Desktop.Compilation;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.MapSource;
using Material.Icons;

namespace IW4.Radiant.Desktop.Views;

public partial class ViewportWorkspace
{
    public Control? StatusBarContent
    {
        get => StatusBarHost.Child;
        set => StatusBarHost.Child = value;
    }

    private string? _buildProblem;
    private IReadOnlyList<MapBuildIssue> _buildIssues = [];
    private SelectionPath? _buildErrorLocation;
    private Func<SelectionPath, bool>? _buildNavigator;
    private Action<MapBuildIssue>? _buildIssueAction;
    private Func<Task>? _previewBuild;
    private EditorSession? _buildSession;
    private MapDocument? _buildDocument;
    private long _buildRevision;
    private bool _buildResultsStale;

    internal void ShowConsole()
    {
        if (_dialogs?.BlocksInput == true) return;
        OutputTabs.SelectedIndex = 0;
        OutputDrawerToggle.IsChecked = true;
    }

    internal void SetBuildResult(string output, string? problem, IReadOnlyList<MapBuildIssue> issues,
        SelectionPath? location, EditorSession session, Func<SelectionPath, bool> navigate,
        Action<MapBuildIssue> issueAction, Func<Task>? preview)
    {
        if (!ReferenceEquals(_buildSession, session))
        {
            if (_buildSession is not null) _buildSession.Changed -= BuildSession_Changed;
            _buildSession = session;
            session.Changed += BuildSession_Changed;
        }
        _buildDocument = session.Document;
        _buildRevision = session.ContentRevision;
        _buildResultsStale = false;
        BuildOutputText.Text = output;
        _buildProblem = problem;
        _buildIssues = issues;
        _buildErrorLocation = location;
        _buildNavigator = navigate;
        _buildIssueAction = issueAction;
        _previewBuild = preview;
        BuildIssuesPanel.Children.Clear();
        foreach (MapBuildIssue issue in issues)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            row.Children.Add(new TextBlock { Text = issue.Message, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Classes = { "buildProblem" } });
            var action = new Button { Content = issue.Action, Tag = issue };
            action.Classes.Add("panelAction");
            action.Click += BuildIssue_Click;
            Grid.SetColumn(action, 1);
            row.Children.Add(action);
            BuildIssuesPanel.Children.Add(row);
        }
        BuildProblemText.Text = issues.Count == 0 ? problem ?? "" : "";
        BuildProblemText.IsVisible = problem is not null && issues.Count == 0;
        ShowBuildProblemButton.IsVisible = BuildProblemText.IsVisible && location is not null;
        ShowBuildProblemButton.IsEnabled = ShowBuildProblemButton.IsVisible;
        PreviewBuildButton.IsVisible = preview is not null;
        RefreshProblemsSummary();
        if (problem is not null) ShowConsole();
    }

    private void RefreshConsoleOutput()
    {
        string[] rendererProblems = RendererProblems();
        RendererErrorText.Text = string.Join(Environment.NewLine + Environment.NewLine, rendererProblems);
        RendererErrorText.IsVisible = rendererProblems.Length != 0;
        RefreshProblemsSummary();
    }

    private string[] RendererProblems() =>
        new[] { CameraView.RendererError, _walkError, _glassShatterError, CameraView.WalkPlayerError }
            .OfType<string>().Where(message => !string.IsNullOrWhiteSpace(message)).ToArray();

    private void RefreshProblemsSummary()
    {
        int count = RendererProblems().Length + (_buildIssues.Count == 0 ? _buildProblem is null ? 0 : 1 : _buildIssues.Count);
        string problems = count == 1 ? "1 problem" : $"{count:N0} problems";
        ProblemsSummary.Text = count == 0 ? "No problems reported" : problems +
            (_buildResultsStale ? " · Last build; rebuild to refresh" : "");
        OutputDrawerLabel.Text = count == 0 ? "Output" : $"Output · {problems}" +
            (_buildResultsStale ? " from last build" : "");
    }

    private void OutputDrawer_Changed(object? sender, RoutedEventArgs e)
    {
        bool open = OutputDrawerToggle.IsChecked == true;
        OutputDrawer.IsVisible = open;
        OutputDrawerChevron.Kind = open ? MaterialIconKind.ChevronDown : MaterialIconKind.ChevronUp;
    }

    private void CloseOutput_Click(object? sender, RoutedEventArgs e) => OutputDrawerToggle.IsChecked = false;

    private void BuildSession_Changed(object? sender, EventArgs e)
    {
        if (_buildSession is null || ReferenceEquals(_buildDocument, _buildSession.Document) &&
            _buildRevision == _buildSession.ContentRevision) return;
        if (ReferenceEquals(_buildDocument, _buildSession.Document))
        {
            _buildRevision = _buildSession.ContentRevision;
            _buildResultsStale = _buildProblem is not null || _buildIssues.Count != 0;
            RefreshProblemsSummary();
            return;
        }
        _buildDocument = _buildSession.Document;
        _buildRevision = _buildSession.ContentRevision;
        _buildResultsStale = false;
        _buildProblem = null;
        _buildIssues = [];
        _buildErrorLocation = null;
        _buildNavigator = null;
        _buildIssueAction = null;
        BuildIssuesPanel.Children.Clear();
        BuildProblemText.Text = "";
        BuildProblemText.IsVisible = ShowBuildProblemButton.IsVisible = false;
        RefreshProblemsSummary();
    }

    private void BuildIssue_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs?.BlocksInput == true || sender is not Button { Tag: MapBuildIssue issue }) return;
        if (issue.Kind == MapBuildIssueKind.Material)
        {
            if (issue.Location is { } location && _buildNavigator?.Invoke(location) == true) return;
            ShowBrowser(0);
            return;
        }
        _buildIssueAction?.Invoke(issue);
    }

    private void ShowBuildProblem_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs?.BlocksInput == true || _buildErrorLocation is not { } location || _buildNavigator is null) return;
        if (_buildNavigator(location)) return;
        ShowBuildProblemButton.IsEnabled = false;
        BuildProblemText.Text = (_buildProblem ?? "") + Environment.NewLine +
            "This object is no longer selectable. Check its visibility and rebuild.";
    }

    private async void PreviewBuild_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogs?.BlocksInput == true || _previewBuild is null) return;
        await _previewBuild();
    }
}

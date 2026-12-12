using FluentGit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static FluentGit.Views.HistoryVisuals;

namespace FluentGit.Views;

public sealed partial class HistoryView
{
    private readonly Grid _panes = Grid(Star(), Auto, Star());
    private readonly Border _historyCard;
    private readonly PaneDivider _horizontalDivider, _verticalDivider;
    private readonly Button _orientationButton = Icon("", "");
    private readonly TextBlock _hashColumn = Text(L.Text("哈希"), 11, true, Muted);
    private readonly Border _splitLine = new() { Background = Muted };
    private bool _verticalLayout;
    private double _historyHeightShare = 1.05 / 2.05, _historyWidthShare = .34;

    private ColumnDefinition _inspectorFiles = null!, _inspectorDiff = null!;
    private PaneDivider _inspectorDivider = null!;
    internal void BindLayout(WorkspaceLayout layout, Action save)
    {
        _historyWidthShare = layout.HistoryWidth;
        _historyHeightShare = layout.HistoryHeight;
        _inspectorFiles.Width = Star(layout.InspectorFiles);
        _inspectorDiff.Width = Star(1 - layout.InspectorFiles);
        void Store()
        {
            layout.HistoryWidth = _historyWidthShare;
            layout.HistoryHeight = _historyHeightShare;
            layout.InspectorFiles = _inspectorFiles.Width.Value;
            save();
        }
        _horizontalDivider.ResizeCompleted += Store;
        _verticalDivider.ResizeCompleted += Store;
        _inspectorDivider.ResizeCompleted += Store;
        ApplyPaneLayout();
    }

    private void ApplyPaneLayout()
    {
        bool split = !_standaloneLayout && _detailsCard.Visibility == Visibility.Visible;
        var rows = _panes.RowDefinitions;
        var cols = _panes.ColumnDefinitions;
        cols[0].Width = Star(split && _verticalLayout ? _historyWidthShare : 1);
        cols[2].Width = split && _verticalLayout ? Star(1 - _historyWidthShare) : new(0);
        rows[0].Height = Star(split && !_verticalLayout ? _historyHeightShare : 1);
        rows[2].Height = split && !_verticalLayout ? Star(1 - _historyHeightShare) : new(0);
        Microsoft.UI.Xaml.Controls.Grid.SetColumn(_detailsCard, split && _verticalLayout ? 2 : 0);
        Microsoft.UI.Xaml.Controls.Grid.SetRow(_detailsCard, split && !_verticalLayout ? 2 : 0);
        _historyCard.Visibility = _standaloneLayout ? Visibility.Collapsed : Visibility.Visible;
        _horizontalDivider.Visibility = split && !_verticalLayout ? Visibility.Visible : Visibility.Collapsed;
        _verticalDivider.Visibility = split && _verticalLayout ? Visibility.Visible : Visibility.Collapsed;

        if (_orientationButton.Content is not Border)
            _orientationButton.Content = new Border { Width = 16, Height = 14, CornerRadius = new(2),
                BorderThickness = new(1), BorderBrush = Muted, Child = _splitLine };
        _splitLine.Width = _verticalLayout ? double.NaN : 1;
        _splitLine.Height = _verticalLayout ? 1 : double.NaN;
        string action = _verticalLayout ? L.Text("切换到水平视图（上下排列）") : L.Text("切换到垂直视图（左右排列）");
        Chrome.Name(_orientationButton, action);
        ToolTipService.SetToolTip(_orientationButton, action);
        UpdateHistoryColumns();
    }

    private void ResizeHistory(double size, bool vertical)
    {
        double total = vertical ? _historyCard.ActualWidth + _detailsCard.ActualWidth : _historyCard.ActualHeight + _detailsCard.ActualHeight;
        if (total <= 0) return;
        double minimum = vertical ? Math.Min(180, total * .32) : Math.Min(80, total * .4);
        double otherMinimum = vertical ? Math.Min(280, total * .45) : minimum;
        double share = Math.Clamp(size, minimum, total - otherMinimum) / total;
        if (vertical)
        {
            _historyWidthShare = share;
            _panes.ColumnDefinitions[0].Width = Star(share);
            _panes.ColumnDefinitions[2].Width = Star(1 - share);
        }
        else
        {
            _historyHeightShare = share;
            _panes.RowDefinitions[0].Height = Star(share);
            _panes.RowDefinitions[2].Height = Star(1 - share);
        }
    }

    private void UpdateHistoryColumns()
    {
        bool switched = (_hashColumn.Visibility == Visibility.Collapsed) != _verticalLayout;
        _hashColumn.Visibility = _verticalLayout ? Visibility.Collapsed : Visibility.Visible;
        bool author = !_verticalLayout && _historyCard.ActualWidth > 630;
        bool date = !_verticalLayout && _historyCard.ActualWidth > 470;
        if (!switched && _showAuthor == author && _showDate == date) return;
        _showAuthor = author;
        _showDate = date;
        _authorColumn.Visibility = author ? Visibility.Visible : Visibility.Collapsed;
        _dateColumn.Visibility = date ? Visibility.Visible : Visibility.Collapsed;
        if (_history.ItemsSource is IEnumerable<HistoryGraphRow> rows)
            foreach (var row in rows) row.SetColumns(_authorColumn.Visibility, _dateColumn.Visibility, _verticalLayout);
    }
}

using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using Nova.App.ViewModels;

namespace Nova.App.Views;

public partial class MainWindow : Window
{
    private ChatTurnItemViewModel? _trackedLatestTurn;
    private bool _autoScrollEnabled = true;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;

        if (ChatScrollViewer is not null)
            ChatScrollViewer.ScrollChanged += OnChatScrollChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.CopyToClipboardRequested += async text =>
            {
                if (Clipboard is not null)
                    await Clipboard.SetTextAsync(text);
            };

            vm.Autopilot.Messages.CollectionChanged -= OnMessagesCollectionChanged;
            vm.Autopilot.Messages.CollectionChanged += OnMessagesCollectionChanged;
            AttachLatestTurnTracker(vm.Autopilot.Messages.LastOrDefault());
        }
    }

    private void OnChatScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (ChatScrollViewer is null)
            return;

        // Only disable auto-scroll when the user intentionally scrolls up away from the bottom.
        var distanceFromBottom = ChatScrollViewer.Extent.Height - (ChatScrollViewer.Offset.Y + ChatScrollViewer.Viewport.Height);
        _autoScrollEnabled = distanceFromBottom <= 40;
    }

    private void OnMessagesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            AttachLatestTurnTracker(vm.Autopilot.Messages.LastOrDefault());

        if (e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Reset)
        {
            _autoScrollEnabled = true;
            ScrollChatToEnd();
        }
    }

    private void AttachLatestTurnTracker(ChatTurnItemViewModel? latest)
    {
        if (ReferenceEquals(_trackedLatestTurn, latest))
            return;

        if (_trackedLatestTurn is not null)
            _trackedLatestTurn.PropertyChanged -= OnLatestTurnPropertyChanged;

        _trackedLatestTurn = latest;

        if (_trackedLatestTurn is not null)
            _trackedLatestTurn.PropertyChanged += OnLatestTurnPropertyChanged;
    }

    private void OnLatestTurnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_autoScrollEnabled)
            return;

        if (e.PropertyName is nameof(ChatTurnItemViewModel.DisplayedText)
            or nameof(ChatTurnItemViewModel.IsThinkingExpanded))
        {
            ScrollChatToEnd();
        }
    }

    private void ScrollChatToEnd()
    {
        Dispatcher.UIThread.Post(() => ChatScrollViewer?.ScrollToEnd(), DispatcherPriority.Loaded);
    }
}

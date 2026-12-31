using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Yukino.Presentation.ViewModels;

namespace Yukino.Presentation.Views;

public partial class ChatWindow : Window
{
    private ChatViewModel? _viewModel;
    private readonly HashSet<ChatMessageItem> _observed = new();
    private ScrollViewer? _scroller;
    private bool _followLatest = true;
    private bool _scrollQueued;
    private bool _userScrollPending;
    private bool _closed;
    public ChatWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += OnClosed;
        MessagesList.PreviewMouseWheel += (_, _) => MarkUserScroll();
        MessagesList.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)
                MarkUserScroll();
        };
        MessagesList.AddHandler(ScrollBar.ScrollEvent, new ScrollEventHandler((_, _) => MarkUserScroll()));
    }
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null || DataContext is not ChatViewModel vm) return;
        _viewModel = vm;
        vm.Messages.CollectionChanged += OnMessagesChanged;
        SyncSubscriptions();
        _scroller = FindScroller(MessagesList);
        if (_scroller is not null) _scroller.ScrollChanged += OnScrollChanged;
        QueueScroll();
    }
    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        if (_viewModel is not null) _viewModel.Messages.CollectionChanged -= OnMessagesChanged;
        foreach (var item in _observed) item.PropertyChanged -= OnMessageChanged;
        _observed.Clear();
        if (_scroller is not null) _scroller.ScrollChanged -= OnScrollChanged;
        _viewModel = null;
    }
    private void SyncSubscriptions()
    {
        if (_viewModel is null) return;
        foreach (var item in _observed.Where(item => !_viewModel.Messages.Contains(item)).ToArray())
        { item.PropertyChanged -= OnMessageChanged; _observed.Remove(item); }
        foreach (var item in _viewModel.Messages)
            if (_observed.Add(item)) item.PropertyChanged += OnMessageChanged;
    }
    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        SyncSubscriptions();
        if (_viewModel?.IsLoadingHistory == true) return;
        if (e.NewItems?.OfType<ChatMessageItem>().Any(item => item.Role == "User") == true) _followLatest = true;
        QueueScroll();
    }
    private void OnMessageChanged(object? sender, PropertyChangedEventArgs e) => QueueScroll();
    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // 虚拟化也会改变滚动偏移；只有明确的滚动输入才改变跟随意图。
        if (_userScrollPending)
            _followLatest = e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 4;
        if (e.ExtentHeightChange != 0) QueueScroll();
    }
    private void MarkUserScroll()
    {
        _followLatest = false;
        _userScrollPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            _userScrollPending = false;
            if (!_closed && _scroller is not null)
                _followLatest = _scroller.VerticalOffset >= _scroller.ScrollableHeight - 4;
        }));
    }
    private void QueueScroll()
    {
        if (_closed || !_followLatest || _scrollQueued) return;
        _scrollQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _scrollQueued = false;
            if (_closed || !_followLatest || _viewModel?.Messages.Count is not > 0) return;
            MessagesList.ScrollIntoView(_viewModel.Messages[^1]);
            MessagesList.UpdateLayout();
            _scroller?.ScrollToEnd();
        }));
    }
    private static ScrollViewer? FindScroller(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindScroller(VisualTreeHelper.GetChild(root, i)) is { } result) return result;
        return null;
    }
    private void LoadEarlier_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        _followLatest = false;
        var anchor = _viewModel.Messages.FirstOrDefault();
        _viewModel.LoadEarlierHistoryCommand.Execute(null);
        if (anchor is not null) MessagesList.ScrollIntoView(anchor);
    }
    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var app = (App)Application.Current;
        new SettingsWindow { DataContext = app.Services.GetRequiredService<SettingsViewModel>(), Owner = this }.ShowDialog();
    }
    private void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            if (DataContext is ChatViewModel vm && vm.SendCommand.CanExecute(null)) vm.SendCommand.Execute(null);
        }
    }

    // 无边框窗：拖动 / 最小化 / 关闭
    private void Root_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (IsInteractive(e.OriginalSource as DependencyObject)) return;
        DragMove();
    }

    private static bool IsInteractive(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is ButtonBase or TextBox or ScrollBar or ListBox or ListBoxItem) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ClearMessages_Click(object sender, RoutedEventArgs e)
    {
        var vm = _viewModel ?? DataContext as ChatViewModel;
        if (vm is null) return;
        var result = MessageBox.Show(this, "确定要清空全部对话记录吗？此操作不可恢复。", "清空对话",
            MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (result != MessageBoxResult.OK) return;
        vm.ClearCommand.Execute(null);
    }
}

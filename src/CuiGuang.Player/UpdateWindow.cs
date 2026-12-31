using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Updates;

namespace CuiGuang.Player;

sealed class UpdateWindow : Window
{
    readonly TextBlock status = new() { Text = "正在检查版本…", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White };
    readonly TextBlock percent = new() { Width = 54, TextAlignment = TextAlignment.Right, Foreground = Brushes.Gainsboro };
    readonly ProgressBar bar = new() { Height = 7, IsIndeterminate = true, Maximum = 1, BorderThickness = new(0) };
    readonly Button cancel = new() { Content = "取消更新", Padding = new(16, 5, 16, 5), HorizontalAlignment = HorizontalAlignment.Right };

    public static UpdateSession Prepare(string gameRoot, bool interactive)
    {
        if (!interactive || !UpdateSession.IsConfigured(gameRoot))
            return UpdateSession.PrepareAsync(gameRoot).GetAwaiter().GetResult();

        // The modal dispatcher keeps cancellation responsive while verification and I/O run off the UI thread.
        using var stop = new CancellationTokenSource();
        var window = new UpdateWindow(stop);
        UpdateSession? session = null;
        ExceptionDispatchInfo? failure = null;
        window.Loaded += async (_, _) =>
        {
            var progress = new Progress<UpdateProgress>(window.Report);
            try
            {
                session = await UpdateSession.PrepareAsync(gameRoot, progress, stop.Token);
            }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
            finally { window.Close(); }
        };
        window.Closing += (_, e) =>
        {
            if (session != null || failure != null) return;
            e.Cancel = true;
            window.Cancel(stop);
        };
        window.ShowDialog();
        failure?.Throw();
        return session ?? throw new InvalidOperationException("无法确认游戏版本。");
    }

    UpdateWindow(CancellationTokenSource stop)
    {
        Title = "游戏更新";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 13;
        Background = new SolidColorBrush(Color.FromRgb(30, 33, 38));
        bar.Foreground = new SolidColorBrush(Color.FromRgb(255, 155, 72));
        bar.Background = new SolidColorBrush(Color.FromRgb(63, 68, 76));
        var panel = new StackPanel { Margin = new Thickness(24, 22, 24, 18) };
        var progress = new DockPanel { Margin = new Thickness(0, 12, 0, 18) };
        DockPanel.SetDock(percent, Dock.Right);
        progress.Children.Add(percent);
        progress.Children.Add(bar);
        panel.Children.Add(status);
        panel.Children.Add(progress);
        panel.Children.Add(cancel);
        Content = panel;
        cancel.Click += (_, _) => Cancel(stop);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Cancel(stop); };
    }

    void Cancel(CancellationTokenSource stop)
    {
        if (!cancel.IsEnabled) return;
        cancel.IsEnabled = false;
        status.Text = "正在取消更新，检查本地版本…";
        percent.Text = "";
        bar.IsIndeterminate = true;
        stop.Cancel();
    }

    void Report(UpdateProgress value)
    {
        if (!cancel.IsEnabled || !IsVisible) return;
        status.Text = value.Message;
        bar.IsIndeterminate = value.Total <= 0;
        bar.Value = value.Total > 0 ? Math.Clamp((double)value.Completed / value.Total, 0, 1) : 0;
        percent.Text = bar.IsIndeterminate ? "" : bar.Value.ToString("P0");
    }
}

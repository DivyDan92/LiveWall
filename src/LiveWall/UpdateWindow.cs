using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LiveWall;

/// <summary>A small progress window shown while an update downloads and installs.</summary>
public sealed class UpdateWindow : Window
{
    readonly TextBlock _status = new() { Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xD2)), Margin = new Thickness(0, 6, 0, 12) };
    readonly ProgressBar _bar = new() { Height = 6, Minimum = 0, Maximum = 100, BorderThickness = new Thickness(0),
        Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x7C, 0xF6)), Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x33)) };
    readonly Button _cancel = new() { Content = "Cancel", Padding = new Thickness(16, 5, 16, 5), HorizontalAlignment = HorizontalAlignment.Right,
        Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed };

    public event Action? CancelRequested;

    public UpdateWindow(string title)
    {
        Title = "LiveWall";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ShowInTaskbar = true;
        Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x22));
        try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/app.ico")); } catch { }
        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        panel.Children.Add(_status);
        panel.Children.Add(_bar);
        panel.Children.Add(_cancel);
        Content = panel;
        _cancel.Click += (_, _) => { _cancel.IsEnabled = false; CancelRequested?.Invoke(); };
    }

    /// <summary>Updates the message and progress (null = busy, no percentage).</summary>
    public void Set(string status, double? percent, bool canCancel = false)
    {
        _status.Text = status;
        _bar.IsIndeterminate = percent == null;
        if (percent != null) _bar.Value = percent.Value;
        _cancel.Visibility = canCancel ? Visibility.Visible : Visibility.Collapsed;
    }
}

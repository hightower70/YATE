using System;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace YATE.AvaloniaHost.Dialogs;

public partial class AboutDialog : Window
{
    public AboutDialog()
    {
        Version = GetRunningVersion();
        InitializeComponent();
        DataContext = this;
    }

    public string Version { get; }

    private static string GetRunningVersion()
    {
        Version version = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
        return $"{version.Major}.{version.Minor}.{version.Build}";
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}

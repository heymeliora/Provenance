using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Provenance.WinUI.Win32;

namespace Provenance.WinUI.Views.Main;

internal sealed class LeanStartWindow : Window
{
    private readonly Action _cancel;
    private readonly TextBlock _status = new() { Text = "Preparing automatic sign-in…", TextWrapping = TextWrapping.Wrap };
    private readonly Button _cancelButton = new() { Content = "Cancel" };
    private bool _finished;
    private bool _cancelling;

    internal LeanStartWindow(Action cancel)
    {
        _cancel = cancel;
        var content = new StackPanel { Padding = new Thickness(20), Spacing = 12 };
        content.Children.Add(new TextBlock { Text = "Provenance" });
        content.Children.Add(_status);
        content.Children.Add(new ProgressBar { IsIndeterminate = true });
        content.Children.Add(_cancelButton);
        Content = content;
        Title = "Provenance sign-in";
        _cancelButton.Click += (_, _) => Cancel();
        Closed += (_, _) =>
        {
            if (_finished) return;
            _finished = true;
            _cancel();
        };
        WindowLayout.SetSize(this, 400, 220);
    }

    internal void SetStatus(string text)
    {
        _status.Text = text;
        _cancelButton.IsEnabled = !_cancelling;
    }

    internal void Complete()
    {
        if (_finished) return;
        _finished = true;
        Close();
    }

    private void Cancel()
    {
        _cancelButton.IsEnabled = false;
        _cancelling = true;
        _status.Text = "Cancelling…";
        _cancel();
    }
}

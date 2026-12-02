using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;

namespace Provenance.WinUI.ViewModels.Shared;

public sealed class StatusLine : ObservableObject
{
    private DispatcherQueueTimer? _timer;
    private string _text = "";
    private bool _isError;

    public string Text { get => _text; private set => SetProperty(ref _text, value); }
    public bool IsError { get => _isError; private set => SetProperty(ref _isError, value); }

    public void Show(string text) => Set(text, false);
    public void Fail(string text) => Set(text, true);
    public void Clear() => Set("", false);
    public void Soften() => Set(Text, false);
    public void Set(string text, bool isError) => Set(text, isError, null);
    public void Show(string text, TimeSpan clearAfter) => Set(text, false, clearAfter);

    private void Set(string text, bool isError, TimeSpan? clearAfter)
    {
        _timer?.Stop();
        Text = text;
        IsError = isError;
        if (text.Length == 0 || clearAfter is not { } after) return;
        _timer ??= DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = after;
        _timer.IsRepeating = false;
        _timer.Tick -= ClearOnTick;
        _timer.Tick += ClearOnTick;
        _timer.Start();
    }

    private void ClearOnTick(DispatcherQueueTimer sender, object args) => Clear();
}

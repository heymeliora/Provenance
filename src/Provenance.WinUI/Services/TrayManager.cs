using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Provenance.Common.Settings;
using Provenance.WinUI.Win32;
using Serilog;

namespace Provenance.WinUI.Services;

internal sealed class TrayManager : IDisposable
{
    private const int WmClose = 0x0010, WmSize = 0x0005, WmApp = 0x8000;
    private const int SizeMinimized = 1, WmRButtonUp = 0x0205, WmLButtonUp = 0x0202, WmLButtonDoubleClick = 0x0203;
    private const int NinBalloonUserClick = 0x0405;
    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2;
    private const uint NifMessage = 1, NifIcon = 2, NifTip = 4, NifInfo = 0x10;
    private const uint NiifInfo = 1, MfString = 0, TpmRightButton = 2, TpmRightAlign = 8, TpmReturnCommand = 0x100;
    private const uint MenuOpen = 1, MenuFriends = 2, MenuLogout = 3, MenuExit = 4;
    private const int SwHide = 0, SwRestore = 9;
    private const uint CallbackMessage = WmApp + 0x51;
    private static readonly uint TaskbarCreated = TrayApi.RegisterWindowMessage("TaskbarCreated");

    private readonly Window _window;
    private readonly SettingsService _settings;
    private readonly Func<bool> _loggedIn;
    private readonly Func<bool> _idleForReuse;
    private readonly Action _openFriends;
    private readonly Func<Task> _logout;
    private readonly IntPtr _hwnd;
    private readonly WndProc _wndProc;
    private readonly IntPtr _originalProc;
    private bool _iconAdded;
    private bool _hidden;
    private bool _exiting;
    private bool _sessionEnding;
    private bool _disposed;
    private Action? _noticeActivated;

    internal TrayManager(Window window, SettingsService settings, Func<bool> loggedIn, Func<bool> idleForReuse,
        Action openFriends, Func<Task> logout)
    {
        _window = window;
        _settings = settings;
        _loggedIn = loggedIn;
        _idleForReuse = idleForReuse;
        _openFriends = openFriends;
        _logout = logout;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        _wndProc = HandleMessage;
        _originalProc = TrayApi.GetWindowLong(_hwnd, TrayApi.GwlpWndProc);
        TrayApi.SetWindowLong(_hwnd, TrayApi.GwlpWndProc, Marshal.GetFunctionPointerForDelegate(_wndProc));
        window.Closed += (_, _) => Dispose();
    }

    private IntPtr HandleMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        // This delegate runs inside User32. Never allow a managed exception to cross
        // the unmanaged window-procedure boundary; doing so can terminate WinUI with
        // a stowed XAML/COM exception that bypasses the app's normal exception log.
        try { return HandleMessageCore(hwnd, message, wParam, lParam); }
        catch (Exception ex)
        {
            Log.Error(ex, "Tray window callback failed for message 0x{Message:X4}", message);
            return TrayApi.CallWindowProc(_originalProc, hwnd, message, wParam, lParam);
        }
    }

    private IntPtr HandleMessageCore(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == TrayCopy.ReuseMessage && _iconAdded && _hidden && _idleForReuse())
        {
            _window.DispatcherQueue.TryEnqueue(RestoreWindow);
            return new IntPtr(1);
        }
        if (TaskbarCreated != 0 && message == TaskbarCreated && _iconAdded)
        {
            _iconAdded = false;
            AddIcon();
            return IntPtr.Zero;
        }
        if (message == TrayApi.WmQueryEndSession)
        {
            _sessionEnding = true;
            return TrayApi.CallWindowProc(_originalProc, hwnd, message, wParam, lParam);
        }
        if (message == TrayApi.WmEndSession)
        {
            if (wParam != IntPtr.Zero)
            {
                _sessionEnding = true;
                _exiting = true;
                var logoff = (unchecked((uint)lParam.ToInt64()) & TrayApi.EndSessionLogoff) != 0;
                _window.DispatcherQueue.TryEnqueue(() =>
                {
                    if (_window is Views.Main.MainWindow main) main.OnSessionEnding(logoff ? 1u : 0u);
                });
            }
            else
            {
                _sessionEnding = false;
                _exiting = false;
            }
        }
        if (message == TrayApi.WmClose && !_exiting && !_sessionEnding && _loggedIn() && _settings.Current.KeepSignedInInTray)
        {
            if (HideToTray(showTip: true)) return IntPtr.Zero;
        }
        if (message == WmSize && wParam.ToInt32() == SizeMinimized && _settings.Current.MinimizeToTray
            && !Provenance.Common.Patcher.PolUpdates.GameRunning())
        {
            if (HideToTray(showTip: false)) return IntPtr.Zero;
        }
        if (message == CallbackMessage)
        {
            switch (unchecked((int)lParam.ToInt64()))
            {
                case WmLButtonUp:
                case WmLButtonDoubleClick:
                    RestoreWindow();
                    return IntPtr.Zero;
                case NinBalloonUserClick:
                    var activateNotice = _noticeActivated;
                    _noticeActivated = null;
                    RestoreWindow();
                    activateNotice?.Invoke();
                    return IntPtr.Zero;
                case WmRButtonUp:
                    ShowMenu();
                    return IntPtr.Zero;
            }
        }
        return TrayApi.CallWindowProc(_originalProc, hwnd, message, wParam, lParam);
    }

    private bool HideToTray(bool showTip)
    {
        if (!_iconAdded && !AddIcon()) return false;
        TrayApi.ShowWindow(_hwnd, SwHide);
        _hidden = true;
        if (showTip && !_settings.Current.TrayTipShown)
        {
            ShowTip();
            _settings.SaveChange(s => s.TrayTipShown = true);
        }
        return true;
    }

    internal void HideForLeanStart() => TrayApi.ShowWindow(_hwnd, SwHide);

    internal void HideForGame() => HideToTray(showTip: false);

    internal void ShowAfterGame() => RestoreWindow();

    internal void RestoreFromLeanStart()
    {
        _hidden = false;
        TrayApi.ShowWindow(_hwnd, SwRestore);
        TrayApi.SetForegroundWindow(_hwnd);
    }

    private bool AddIcon()
    {
        var data = NewData();
        if (!TrayApi.ShellNotifyIcon(NimAdd, ref data))
        {
            Log.Warning("Windows couldn't add the Provenance tray icon");
            return false;
        }
        _iconAdded = true;
        return true;
    }

    private void ShowTip()
    {
        var data = NewData();
        data.Flags = NifInfo;
        data.InfoTitle = "Provenance is still running";
        data.Info = "Choose Open Provenance or Exit from the tray icon.";
        data.InfoFlags = NiifInfo;
        TrayApi.ShellNotifyIcon(NimModify, ref data);
    }

    internal bool ShowNotice(string title, string text, Action activated)
    {
        if (!_hidden || !_iconAdded) return false;
        var data = NewData();
        data.Flags = NifInfo;
        data.InfoTitle = title;
        data.Info = text;
        data.InfoFlags = NiifInfo;
        if (!TrayApi.ShellNotifyIcon(NimModify, ref data)) return false;
        _noticeActivated = activated;
        return true;
    }

    private void RestoreWindow()
    {
        _noticeActivated = null;
        if (_iconAdded)
        {
            var data = NewData();
            TrayApi.ShellNotifyIcon(NimDelete, ref data);
            _iconAdded = false;
        }
        TrayApi.ShowWindow(_hwnd, SwRestore);
        _hidden = false;
        TrayApi.SetForegroundWindow(_hwnd);
    }

    private void ShowMenu()
    {
        var menu = TrayApi.CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            TrayApi.AppendMenu(menu, MfString, MenuOpen, "Open Provenance");
            if (_loggedIn())
            {
                TrayApi.AppendMenu(menu, MfString, MenuFriends, "Friends");
                TrayApi.AppendMenu(menu, MfString, MenuLogout, "Log out of PlayOnline");
            }
            TrayApi.AppendMenu(menu, MfString, MenuExit, _loggedIn() ? "Exit and log out" : "Exit");
            TrayApi.GetCursorPos(out var point);
            TrayApi.SetForegroundWindow(_hwnd);
            var picked = TrayApi.TrackPopupMenu(menu, TpmRightButton | TpmRightAlign | TpmReturnCommand, point.X, point.Y, 0, _hwnd, IntPtr.Zero);
            if (picked == MenuOpen) RestoreWindow();
            else if (picked == MenuFriends)
            {
                RestoreWindow();
                _openFriends();
            }
            else if (picked == MenuLogout)
            {
                RestoreWindow();
                _ = _logout();
            }
            else if (picked == MenuExit) ExitFromTray();
            TrayApi.PostMessage(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally { TrayApi.DestroyMenu(menu); }
    }

    private void ExitFromTray()
    {
        _exiting = true;
        if (_iconAdded)
        {
            var data = NewData();
            TrayApi.ShellNotifyIcon(NimDelete, ref data);
            _iconAdded = false;
        }
        TrayApi.PostMessage(_hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
    }

    private TrayApi.NotifyIconData NewData() => new()
    {
        Size = (uint)Marshal.SizeOf<TrayApi.NotifyIconData>(),
        Window = _hwnd,
        Id = 1,
        Flags = NifMessage | NifIcon | NifTip,
        CallbackMessage = CallbackMessage,
        Icon = TrayApi.GetClassLong(_hwnd, TrayApi.GclHicon),
        Tip = "Provenance",
        Info = "",
        InfoTitle = "",
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_iconAdded)
        {
            var data = NewData();
            TrayApi.ShellNotifyIcon(NimDelete, ref data);
            _iconAdded = false;
        }
        if (TrayApi.IsWindow(_hwnd)) TrayApi.SetWindowLong(_hwnd, TrayApi.GwlpWndProc, _originalProc);
        GC.KeepAlive(_wndProc);
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

}

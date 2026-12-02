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
    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2;
    private const uint NifMessage = 1, NifIcon = 2, NifTip = 4, NifInfo = 0x10;
    private const uint NiifInfo = 1, MfString = 0, TpmRightButton = 2, TpmRightAlign = 8, TpmReturnCommand = 0x100;
    private const uint MenuOpen = 1, MenuExit = 2;
    private const int SwHide = 0, SwRestore = 9;
    private const uint CallbackMessage = WmApp + 0x51;
    private static readonly uint TaskbarCreated = TrayApi.RegisterWindowMessage("TaskbarCreated");

    private readonly Window _window;
    private readonly SettingsService _settings;
    private readonly Func<bool> _loggedIn;
    private readonly IntPtr _hwnd;
    private readonly WndProc _wndProc;
    private readonly IntPtr _originalProc;
    private bool _iconAdded;
    private bool _exiting;
    private bool _disposed;

    internal TrayManager(Window window, SettingsService settings, Func<bool> loggedIn)
    {
        _window = window;
        _settings = settings;
        _loggedIn = loggedIn;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        _wndProc = HandleMessage;
        _originalProc = TrayApi.GetWindowLong(_hwnd, TrayApi.GwlpWndProc);
        TrayApi.SetWindowLong(_hwnd, TrayApi.GwlpWndProc, Marshal.GetFunctionPointerForDelegate(_wndProc));
        window.Closed += (_, _) => Dispose();
    }

    private IntPtr HandleMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (TaskbarCreated != 0 && message == TaskbarCreated && _iconAdded)
        {
            _iconAdded = false;
            AddIcon();
            return IntPtr.Zero;
        }
        if (message == WmClose && !_exiting && _loggedIn() && _settings.Current.KeepSignedInInTray)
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
        if (showTip && !_settings.Current.TrayTipShown)
        {
            ShowTip();
            _settings.SaveChange(s => s.TrayTipShown = true);
        }
        return true;
    }

    internal void HideForLeanStart() => TrayApi.ShowWindow(_hwnd, SwHide);

    internal void RestoreFromLeanStart()
    {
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

    private void RestoreWindow()
    {
        if (_iconAdded)
        {
            var data = NewData();
            TrayApi.ShellNotifyIcon(NimDelete, ref data);
            _iconAdded = false;
        }
        TrayApi.ShowWindow(_hwnd, SwRestore);
        TrayApi.SetForegroundWindow(_hwnd);
    }

    private void ShowMenu()
    {
        var menu = TrayApi.CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            TrayApi.AppendMenu(menu, MfString, MenuOpen, "Open Provenance");
            TrayApi.AppendMenu(menu, MfString, MenuExit, "Exit");
            TrayApi.GetCursorPos(out var point);
            TrayApi.SetForegroundWindow(_hwnd);
            var picked = TrayApi.TrackPopupMenu(menu, TpmRightButton | TpmRightAlign | TpmReturnCommand, point.X, point.Y, 0, _hwnd, IntPtr.Zero);
            if (picked == MenuOpen) RestoreWindow();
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

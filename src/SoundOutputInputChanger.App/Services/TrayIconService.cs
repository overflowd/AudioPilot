using System.Runtime.InteropServices;
using System.Windows.Threading;
using SoundOutputInputChanger.App.ViewModels;
using SoundOutputInputChanger.Core.Engine;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace SoundOutputInputChanger.App.Services;

public sealed class TrayIconService : IDisposable
{
    private const int MaxNotifyIconTooltipLength = 127;

    private readonly AutomationCoordinator _coordinator;
    private readonly Action _onOpenWindow;
    private readonly Action _onExitRequested;
    private readonly Dispatcher? _dispatcher;

    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _contextMenu;
    private readonly Forms.ToolStripMenuItem _statusHeaderItem;
    private readonly Forms.ToolStripMenuItem _switchProfileItem;
    private readonly Forms.ToolStripMenuItem _pauseResumeItem;
    private readonly Drawing.Icon? _ownedIcon;

    private bool _disposed;

    public TrayIconService(
        AutomationCoordinator coordinator,
        Action onOpenWindow,
        Action onExitRequested)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _onOpenWindow = onOpenWindow ?? throw new ArgumentNullException(nameof(onOpenWindow));
        _onExitRequested = onExitRequested ?? throw new ArgumentNullException(nameof(onExitRequested));
        _dispatcher = System.Windows.Application.Current?.Dispatcher;

        _contextMenu = new Forms.ContextMenuStrip();
        _contextMenu.Opening += OnContextMenuOpening;

        _statusHeaderItem = new Forms.ToolStripMenuItem { Enabled = false };
        _switchProfileItem = new Forms.ToolStripMenuItem("Switch Profile");
        _pauseResumeItem = new Forms.ToolStripMenuItem();
        _pauseResumeItem.Click += (_, _) => _coordinator.SetPaused(!_coordinator.IsPaused);

        var openWindowItem = new Forms.ToolStripMenuItem("Open Window");
        openWindowItem.Click += (_, _) => _onOpenWindow();

        var exitItem = new Forms.ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => _onExitRequested();

        _contextMenu.Items.Add(_statusHeaderItem);
        _contextMenu.Items.Add(new Forms.ToolStripSeparator());
        _contextMenu.Items.Add(_switchProfileItem);
        _contextMenu.Items.Add(_pauseResumeItem);
        _contextMenu.Items.Add(new Forms.ToolStripSeparator());
        _contextMenu.Items.Add(openWindowItem);
        _contextMenu.Items.Add(exitItem);

        _ownedIcon = TryLoadAppIcon() ?? TryCreateProgrammaticAudioIcon();

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _ownedIcon ?? Drawing.SystemIcons.Application,
            ContextMenuStrip = _contextMenu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => _onOpenWindow();

        _coordinator.StateChanged += OnCoordinatorStateChanged;
        RefreshTrayState();
    }

    public void RefreshTrayState()
    {
        if (_disposed)
        {
            return;
        }

        var status = MainWindowViewModel.FormatStatusBadgeText(_coordinator);
        var tooltip = $"AudioPilot — {status}";
        if (tooltip.Length > MaxNotifyIconTooltipLength)
        {
            tooltip = tooltip[..(MaxNotifyIconTooltipLength - 3)] + "...";
        }

        _notifyIcon.Text = tooltip;
        _statusHeaderItem.Text = $"Status: {status}";
        _pauseResumeItem.Text = _coordinator.IsPaused ? "Resume Automation" : "Pause Automation";

        RebuildProfileSubmenu();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _coordinator.StateChanged -= OnCoordinatorStateChanged;
        _contextMenu.Opening -= OnContextMenuOpening;

        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip = null;
        _notifyIcon.Dispose();
        _contextMenu.Dispose();
        _ownedIcon?.Dispose();
    }

    private void OnCoordinatorStateChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcher is not null && !_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(RefreshTrayState);
            return;
        }

        RefreshTrayState();
    }

    private void OnContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        RefreshTrayState();
    }

    private void RebuildProfileSubmenu()
    {
        var existingItems = new Forms.ToolStripItem[_switchProfileItem.DropDownItems.Count];
        _switchProfileItem.DropDownItems.CopyTo(existingItems, 0);
        _switchProfileItem.DropDownItems.Clear();
        foreach (var existing in existingItems)
        {
            existing.Dispose();
        }

        var lockedId = _coordinator.ManualLockedProfileId;

        var autoItem = new Forms.ToolStripMenuItem("Auto")
        {
            Checked = lockedId is null
        };
        autoItem.Click += (_, _) => _coordinator.SetManualLock(null);
        _switchProfileItem.DropDownItems.Add(autoItem);

        var profiles = _coordinator.Config.Profiles;
        if (profiles.Count > 0)
        {
            _switchProfileItem.DropDownItems.Add(new Forms.ToolStripSeparator());

            foreach (var profile in profiles)
            {
                var profileId = profile.Id;
                var label = string.IsNullOrWhiteSpace(profile.Name) ? "Unnamed Profile" : profile.Name;
                var item = new Forms.ToolStripMenuItem(label)
                {
                    Checked = lockedId == profileId
                };
                item.Click += (_, _) => _coordinator.SetManualLock(profileId);
                _switchProfileItem.DropDownItems.Add(item);
            }
        }
    }

    private static Drawing.Icon? TryLoadAppIcon()
    {
        try
        {
            if (System.Windows.Application.Current is null)
            {
                return null;
            }

            var resourceInfo = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/AudioPilot.ico", UriKind.Absolute));
            if (resourceInfo?.Stream is null)
            {
                return null;
            }

            using var stream = resourceInfo.Stream;
            return new Drawing.Icon(stream, new Drawing.Size(32, 32));
        }
        catch
        {
            return null;
        }
    }

    private static Drawing.Icon? TryCreateProgrammaticAudioIcon()
    {
        try
        {
            using var bitmap = new Drawing.Bitmap(32, 32, Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Drawing.Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Drawing.Color.Transparent);

                // Rounded Fluent accent badge background
                using var bgBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 0, 120, 212));
                g.FillEllipse(bgBrush, 1, 1, 30, 30);

                // Crisp white speaker body
                using var speakerBrush = new Drawing.SolidBrush(Drawing.Color.White);
                var speakerPoints = new[]
                {
                    new Drawing.PointF(7f, 13f),
                    new Drawing.PointF(12f, 13f),
                    new Drawing.PointF(17.5f, 8.5f),
                    new Drawing.PointF(17.5f, 23.5f),
                    new Drawing.PointF(12f, 19f),
                    new Drawing.PointF(7f, 19f)
                };
                g.FillPolygon(speakerBrush, speakerPoints);

                // Sound waves
                using var wavePen = new Drawing.Pen(Drawing.Color.White, 2f)
                {
                    StartCap = Drawing.Drawing2D.LineCap.Round,
                    EndCap = Drawing.Drawing2D.LineCap.Round
                };
                g.DrawArc(wavePen, 16f, 11.5f, 6.5f, 9f, -55f, 110f);
                g.DrawArc(wavePen, 17.5f, 8.5f, 9f, 15f, -55f, 110f);
            }

            nint hIcon = bitmap.GetHicon();
            try
            {
                using var tempIcon = Drawing.Icon.FromHandle(hIcon);
                return (Drawing.Icon)tempIcon.Clone();
            }
            finally
            {
                _ = DestroyIcon(hIcon);
            }
        }
        catch
        {
            return null;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);
}

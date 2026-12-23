using System.Drawing;
using System.Windows.Forms;
using LibVLCSharp.WinForms;
using Microsoft.Extensions.Logging;

namespace Audexa.MediaAgent.Display;

/// <summary>Owns and protects the borderless output windows used by the Media Agent.</summary>
/// <remarks>All methods must be called on the PlaybackUiThread.</remarks>
public sealed class DisplayWindowManager
{
    private static readonly TimeSpan WatchdogInterval = TimeSpan.FromSeconds(2);

    private readonly ILogger<DisplayWindowManager> _logger;
    private readonly Dictionary<string, DisplayOutputWindow> _windows =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Rectangle> _desiredDisplays =
        new(StringComparer.OrdinalIgnoreCase);
    private System.Windows.Forms.Timer? _watchdog;
    private bool _disposed;

    public DisplayWindowManager(ILogger<DisplayWindowManager> logger)
    {
        _logger = logger;
    }

    public IReadOnlyCollection<string> DisplayKeys => _windows.Keys.ToArray();

    public VideoView GetOrCreate(string displayKey, Screen screen)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayKey);
        ArgumentNullException.ThrowIfNull(screen);

        _desiredDisplays[displayKey] = screen.Bounds;
        EnsureWatchdog();

        if (_windows.TryGetValue(displayKey, out var existing) && existing.IsHealthy)
        {
            existing.UpdateBounds(screen.Bounds);
            existing.EnsureVisible();
            return existing.VideoView;
        }

        if (existing is not null)
        {
            _windows.Remove(displayKey);
            existing.Dispose();
            _logger.LogWarning("Recreating lost output window for {DisplayKey}", displayKey);
        }

        var outputWindow = new DisplayOutputWindow(displayKey, screen.Bounds);
        _windows[displayKey] = outputWindow;
        outputWindow.ShowInitial();

        _logger.LogInformation(
            "Created protected display output window for {DisplayKey} at {Bounds}",
            displayKey, screen.Bounds);

        return outputWindow.VideoView;
    }

    /// <summary>Creates black output windows only for selected, currently available displays.</summary>
    public void ReconcileSelectedDisplays(IReadOnlyCollection<Screen> screens)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(screens);

        var selected = screens.ToDictionary(
            screen => screen.DeviceName,
            screen => screen.Bounds,
            StringComparer.OrdinalIgnoreCase);

        foreach (var staleKey in _desiredDisplays.Keys
                     .Where(key => !selected.ContainsKey(key))
                     .ToArray())
        {
            Close(staleKey);
        }

        foreach (var screen in screens)
            _ = GetOrCreate(screen.DeviceName, screen);

        EnsureWatchdog();
    }

    /// <summary>Closes an output window under manager control and removes its watchdog target.</summary>
    public void Close(string displayKey)
    {
        _desiredDisplays.Remove(displayKey);

        if (!_windows.Remove(displayKey, out var outputWindow))
            return;

        outputWindow.Dispose();
        _logger.LogInformation("Closed display output window for {DisplayKey}", displayKey);
    }

    public void CloseAll()
    {
        _disposed = true;
        _desiredDisplays.Clear();
        _watchdog?.Stop();
        _watchdog?.Dispose();
        _watchdog = null;

        foreach (var displayKey in _windows.Keys.ToArray())
            Close(displayKey);
    }

    private void EnsureWatchdog()
    {
        if (_watchdog is not null || _disposed)
            return;

        _watchdog = new System.Windows.Forms.Timer
        {
            Interval = (int)WatchdogInterval.TotalMilliseconds
        };
        _watchdog.Tick += (_, _) => VerifyWindows();
        _watchdog.Start();
        _logger.LogInformation("Display output watchdog started (interval: {IntervalMs} ms)", _watchdog.Interval);
    }

    private void VerifyWindows()
    {
        if (_disposed)
            return;

        foreach (var target in _desiredDisplays.ToArray())
        {
            var screen = Screen.AllScreens.FirstOrDefault(candidate =>
                string.Equals(candidate.DeviceName, target.Key, StringComparison.OrdinalIgnoreCase));

            // A physically disconnected display is not recreated. It will be restored
            // when the display configuration is reconciled and it becomes available again.
            if (screen is null)
            {
                if (_windows.ContainsKey(target.Key))
                    Close(target.Key);
                continue;
            }

            if (!_windows.TryGetValue(target.Key, out var window) || !window.IsHealthy)
            {
                _logger.LogWarning("Output window for {DisplayKey} is missing or unhealthy; restoring it", target.Key);
                _ = GetOrCreate(target.Key, screen);
                continue;
            }

            window.UpdateBounds(screen.Bounds);
            window.EnsureVisible();
        }
    }

    private sealed class DisplayOutputWindow : IDisposable
    {
        private readonly OutputForm _form;
        private bool _disposed;

        public DisplayOutputWindow(string displayKey, Rectangle bounds)
        {
            _form = new OutputForm(displayKey)
            {
                Name = $"Audexa-{Sanitize(displayKey)}",
                Text = "Audexa Media Output",
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.Manual,
                Bounds = bounds,
                WindowState = FormWindowState.Normal,
                ShowInTaskbar = false,
                TopMost = true,
                BackColor = Color.Black,
                KeyPreview = true
            };

            VideoView = new VideoView
            {
                Dock = DockStyle.Fill,
                BackColor = Color.Black
            };

            _form.Controls.Add(VideoView);
        }

        public VideoView VideoView { get; }
        public bool IsHealthy => !_disposed && !_form.IsDisposed && _form.IsHandleCreated;

        public void UpdateBounds(Rectangle bounds)
        {
            if (!_disposed && !_form.IsDisposed && _form.Bounds != bounds)
                _form.Bounds = bounds;
        }

        public void ShowInitial()
        {
            if (_disposed || _form.IsDisposed)
                return;

            if (!_form.Visible)
                _form.Show();

            _form.TopMost = true;
        }

        /// <summary>Restores visibility/topmost without repeatedly stealing foreground focus.</summary>
        public void EnsureVisible()
        {
            if (_disposed || _form.IsDisposed)
                return;

            if (!_form.Visible)
                _form.Show();

            if (!_form.TopMost)
                _form.TopMost = true;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _form.DisposeFromManager();
            VideoView.Dispose();
        }

        private static string Sanitize(string value) =>
            string.Concat(value.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
    }

    private sealed class OutputForm : Form
    {
        private bool _managerCloseAllowed;

        public OutputForm(string displayKey)
        {
            DisplayKey = displayKey;
            FormClosing += HandleFormClosing;
        }

        public string DisplayKey { get; }

        private void HandleFormClosing(object? sender, FormClosingEventArgs e)
        {
            if (_managerCloseAllowed)
                return;

            e.Cancel = true;
            // Treat any user/system close request as an accidental close attempt.
        }

        public void DisposeFromManager()
        {
            _managerCloseAllowed = true;
            FormClosing -= HandleFormClosing;
            Close();
        }

        protected override void WndProc(ref Message m)
        {
            const int WmSysCommand = 0x0112;
            const int ScClose = 0xF060;

            if (m.Msg == WmSysCommand && (m.WParam.ToInt64() & 0xFFF0) == ScClose)
                return;

            base.WndProc(ref m);
        }
    }
}

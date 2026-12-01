using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using WallpaperManager.ViewModels;

namespace WallpaperManager.Views;

/// <summary>Mostra o número do monitor no canto inferior esquerdo dele, como o "Identificar" do Windows.</summary>
public partial class IdentifyWindow : Window
{
    private const int MarginPx = 48;
    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;

    private readonly MonitorItemViewModel _monitor;

    public IdentifyWindow(MonitorItemViewModel monitor)
    {
        _monitor = monitor;
        InitializeComponent();
        NumberText.Text = monitor.Number.ToString();
        Loaded += (_, _) => PlaceOnMonitor();
        // Ao entrar num monitor com outra escala (DPI), o WPF redimensiona a janela: reposiciona.
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(PlaceOnMonitor, DispatcherPriority.Render);
    }

    /// <summary>Abre uma janela por monitor e fecha todas depois de 2 segundos.</summary>
    public static void ShowFor(IEnumerable<MonitorItemViewModel> monitors)
    {
        var windows = monitors.Select(m => new IdentifyWindow(m)).ToList();
        foreach (var window in windows)
        {
            window.Show();
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            foreach (var window in windows)
            {
                window.Close();
            }
        };
        timer.Start();
    }

    private void PlaceOnMonitor()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        GetWindowRect(hwnd, out var rect);
        int height = rect.Bottom - rect.Top;
        SetWindowPos(hwnd, HwndTopmost,
            _monitor.Info.X + MarginPx, _monitor.Info.Y + _monitor.Info.Height - height - MarginPx,
            0, 0, SwpNoSize | SwpNoActivate);
        Opacity = 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
}

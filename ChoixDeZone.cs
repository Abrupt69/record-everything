using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RecordEverything;

/// <summary>
/// Un voile sur tout le bureau, où l'on trace la zone à enregistrer. Le dessin suit la souris en unités de WPF, mais
/// la zone retenue est lue en pixels réels (GetCursorPos), ce que ffmpeg attend, quelle que soit l'échelle des écrans.
/// Échap ou le clic droit annulent.
/// </summary>
public sealed class ChoixDeZone : Window
{
    private readonly Canvas _toile = new();
    private readonly Path _voile;
    private readonly Rectangle _cadre;
    private readonly TextBlock _mesure;
    private readonly Border _consigne;
    private readonly Zone _bureau = Ecrans.BureauEntier();
    private Point _departEcran;
    private (int X, int Y) _departReel;
    private bool _trace;

    /// <summary>La zone tracée, en pixels réels, null si on a annulé.</summary>
    public Zone? Resultat { get; private set; }

    public ChoixDeZone()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Cursor = Cursors.Cross;
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        Title = "Tracer la zone";

        _voile = new Path { Fill = new SolidColorBrush(Color.FromArgb(110, 0, 0, 0)) };
        _cadre = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x00)), StrokeThickness = 2, Visibility = Visibility.Collapsed,
        };
        _mesure = new TextBlock
        {
            Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14)),
            Padding = new Thickness(8, 3, 8, 3), FontFamily = new FontFamily("Bahnschrift"), FontSize = 14,
            Visibility = Visibility.Collapsed,
        };
        _consigne = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14)), BorderBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x2E, 0x2E)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(16, 10, 16, 10),
            Child = new TextBlock
            {
                Text = "Trace la zone à enregistrer en faisant glisser la souris.   Échap pour annuler.",
                Foreground = new SolidColorBrush(Color.FromRgb(0xED, 0xED, 0xED)), FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 15,
            },
        };
        _toile.Children.Add(_voile);
        _toile.Children.Add(_cadre);
        _toile.Children.Add(_mesure);
        _toile.Children.Add(_consigne);
        Content = _toile;

        SizeChanged += (_, _) => Redessiner(null);
        Loaded += (_, _) =>
        {
            Activate();
            Focus();
            Redessiner(null);
        };
    }

    /// <summary>Le voile couvre tous les écrans, placé en pixels réels.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var poignee = new WindowInteropHelper(this).Handle;
        SetWindowPos(poignee, new IntPtr(-1), _bureau.X, _bureau.Y, _bureau.Largeur, _bureau.Hauteur, 0x0040);   // HWND_TOPMOST, SWP_SHOWWINDOW
    }

    private void Redessiner(Rect? choix)
    {
        var tout = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight));
        if (choix is { } r)
        {
            _voile.Data = new CombinedGeometry(GeometryCombineMode.Exclude, tout, new RectangleGeometry(r));
            _cadre.Visibility = Visibility.Visible;
            Canvas.SetLeft(_cadre, r.X - 1);
            Canvas.SetTop(_cadre, r.Y - 1);
            _cadre.Width = r.Width + 2;
            _cadre.Height = r.Height + 2;
            _consigne.Visibility = Visibility.Collapsed;
        }
        else
        {
            _voile.Data = tout;
            _cadre.Visibility = Visibility.Collapsed;
            _consigne.Visibility = Visibility.Visible;
            _consigne.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            // La consigne au milieu de l'écran principal, là où l'œil est.
            var principal = PointFromScreen(new Point(0, 0));
            Canvas.SetLeft(_consigne, principal.X + (SystemParameters.PrimaryScreenWidth - _consigne.DesiredSize.Width) / 2);
            Canvas.SetTop(_consigne, principal.Y + 48);
        }
    }

    private Zone ZoneReelle()
    {
        var (x, y) = Ecrans.Souris();
        int gauche = Math.Min(x, _departReel.X), haut = Math.Min(y, _departReel.Y);
        return new Zone(gauche, haut, Math.Abs(x - _departReel.X), Math.Abs(y - _departReel.Y)).Inter(_bureau).Paire();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _trace = true;
        _departEcran = e.GetPosition(this);
        _departReel = Ecrans.Souris();
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_trace) return;
        var p = e.GetPosition(this);
        var r = new Rect(_departEcran, p);
        Redessiner(r);
        var z = ZoneReelle();
        _mesure.Text = z.Dimensions;
        _mesure.Visibility = Visibility.Visible;
        Canvas.SetLeft(_mesure, r.X);
        Canvas.SetTop(_mesure, r.Y >= 32 ? r.Y - 32 : r.Bottom + 6);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_trace) return;
        _trace = false;
        ReleaseMouseCapture();
        var z = ZoneReelle();
        if (z.Largeur < 16 || z.Hauteur < 16)
        {
            // Un simple clic : on recommence.
            Redessiner(null);
            _mesure.Visibility = Visibility.Collapsed;
            return;
        }
        Resultat = z;
        DialogResult = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e) => DialogResult = false;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) DialogResult = false;
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr fenetre, IntPtr apres, int x, int y, int l, int h, uint drapeaux);
}

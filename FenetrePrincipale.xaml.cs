using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace RecordEverything;

public partial class FenetrePrincipale : Window
{
    private enum Etat { Repos, Decompte, Enregistre, EnPause, Assemble }

    private readonly Reglages _reglages = new(Path.Combine(Outils.Dossier, "reglages.txt"));
    private readonly DispatcherTimer _minuteur = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private List<Ecran> _ecrans = [];
    private string? _ffmpeg;
    private Zone? _zoneTracee;
    private string _dossier;
    private Etat _etat = Etat.Repos;
    private Enregistreur? _enregistreur;
    private CancellationTokenSource? _decompte;
    private DateTime _debut;
    private string? _dernierFichier;
    private bool _fermerEnsuite;
    private bool _abandonDemande;

    public FenetrePrincipale()
    {
        InitializeComponent();
        LogoPlaque.Source = Logo.Charger("icone.ico", 24);
        var version = typeof(FenetrePrincipale).Assembly.GetName().Version;
        TexteVersion.Text = version is null ? "" : $"v{version.Major}.{version.Minor}";

        // Les choix de la dernière fois.
        _dossier = _reglages.Texte("dossier", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Record Everything"));
        _zoneTracee = _reglages.Zone("zone");
        (_reglages.Texte("source", "ecran") switch { "fenetre" => ChoixFenetre, "zone" => ChoixZone, _ => ChoixEcran }).IsChecked = true;
        (_reglages.Texte("son", "pc") switch { "aucun" => ChoixSansSon, "micro" => ChoixMicro, "les-deux" => ChoixLesDeux, _ => ChoixSonPc }).IsChecked = true;
        (_reglages.Texte("format", "mp4") == "gif" ? ChoixGif : ChoixMp4).IsChecked = true;
        (_reglages.Texte("images", "30") == "60" ? Choix60 : Choix30).IsChecked = true;
        (_reglages.Texte("depart", "decompte") == "tout-de-suite" ? ChoixToutDeSuite : ChoixDecompte).IsChecked = true;

        RafraichirLesEcrans();
        MontrerLeDossier();
        MontrerLaZone();
        ChangerDeSource(null, null);
        ChangerDeSon(null, null);
        ChangerDeFormat(null, null);

        _minuteur.Tick += (_, _) => MontrerLeChrono();
        Loaded += async (_, _) => await PreparerLesOutils();
    }

    // ------------------------------------------------------------ fenêtre et raccourcis

    private HwndSource? _source;
    private const int RaccourciEnregistrer = 1, RaccourciPause = 2, RaccourciImage = 3;

    /// <summary>La barre de titre prend la couleur du fond, et les raccourcis clavier sont réservés pour tout Windows.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var poignee = new WindowInteropHelper(this).Handle;
        var fond = 0x00141414;
        var texte = 0x00A3A3A3;
        var sombre = 1;
        _ = DwmSetWindowAttribute(poignee, 35, ref fond, sizeof(int));     // DWMWA_CAPTION_COLOR
        _ = DwmSetWindowAttribute(poignee, 36, ref texte, sizeof(int));    // DWMWA_TEXT_COLOR
        _ = DwmSetWindowAttribute(poignee, 20, ref sombre, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE

        _source = HwndSource.FromHwnd(poignee);
        _source.AddHook(Ecouter);
        const uint CtrlAlt = 0x0002 | 0x0001 | 0x4000;   // MOD_CONTROL | MOD_ALT | MOD_NOREPEAT
        var pris = new List<string>();
        if (!RegisterHotKey(poignee, RaccourciEnregistrer, CtrlAlt, 0x52)) pris.Add("Ctrl+Alt+R");
        if (!RegisterHotKey(poignee, RaccourciPause, CtrlAlt, 0x50)) pris.Add("Ctrl+Alt+P");
        if (!RegisterHotKey(poignee, RaccourciImage, CtrlAlt, 0x49)) pris.Add("Ctrl+Alt+I");
        if (pris.Count > 0) Ecrire($"Raccourci déjà pris par un autre programme : {string.Join(", ", pris)}.");
    }

    private IntPtr Ecouter(IntPtr fenetre, int message, IntPtr w, IntPtr l, ref bool traite)
    {
        if (message != 0x0312) return IntPtr.Zero;   // WM_HOTKEY
        traite = true;
        switch (w.ToInt32())
        {
            case RaccourciEnregistrer: LancerOuArreter(null, null); break;
            case RaccourciPause: BasculerLaPause(null, null); break;
            case RaccourciImage: PrendreUneImage(null, null); break;
        }
        return IntPtr.Zero;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr fenetre, int attribut, ref int valeur, int taille);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr fenetre, int id, uint modificateurs, uint touche);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr fenetre, int id);

    // ------------------------------------------------------------------ outils

    private async Task PreparerLesOutils()
    {
        _ffmpeg = Outils.TrouverFfmpeg();
        if (_ffmpeg is null)
        {
            // Premier lancement sur un poste qui n'a pas ffmpeg : celui que l'exécutable transporte est déposé dans le profil.
            TexteEtat.Text = "Préparation au premier lancement…";
            Barre.Visibility = Visibility.Visible;
            Barre.IsIndeterminate = true;
            await Task.Run(Outils.Deployer);
            Barre.IsIndeterminate = false;
            Barre.Visibility = Visibility.Collapsed;
            _ffmpeg = Outils.TrouverFfmpeg();
        }
        Bandeau.Visibility = _ffmpeg is null ? Visibility.Visible : Visibility.Collapsed;
        TexteBandeau.Text = "ffmpeg est introuvable sur ce poste : rien ne peut être enregistré.";
        TexteEtat.Text = "Prêt";
        Rafraichir();
    }

    // ------------------------------------------------------------------ source

    private void RafraichirLesEcrans()
    {
        _ecrans = Ecrans.Lister();
        var avant = ListeEcrans.SelectedIndex;
        ListeEcrans.ItemsSource = _ecrans;
        ListeEcrans.SelectedIndex = _ecrans.Count == 0 ? -1 : Math.Clamp(avant < 0 ? int.Parse(_reglages.Texte("ecran", "0")) : avant, 0, _ecrans.Count - 1);
    }

    private void RafraichirLesFenetres(object? sender, EventArgs? e)
    {
        var avant = (ListeFenetres.SelectedItem as FenetreOuverte)?.Poignee;
        var fenetres = Ecrans.Fenetres(new WindowInteropHelper(this).Handle);
        ListeFenetres.ItemsSource = fenetres;
        ListeFenetres.SelectedItem = fenetres.FirstOrDefault(f => f.Poignee == avant) ?? fenetres.FirstOrDefault();
    }

    private void ChangerDeSource(object? sender, RoutedEventArgs? e)
    {
        if (ListeEcrans is null || DetailZone is null) return;
        ListeEcrans.Visibility = ChoixEcran.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ListeFenetres.Visibility = ChoixFenetre.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        DetailZone.Visibility = ChoixZone.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (ChoixFenetre.IsChecked == true) RafraichirLesFenetres(null, null);
        if (ChoixEcran.IsChecked == true) RafraichirLesEcrans();
        Rafraichir();
    }

    private void ChangerDeDetail(object sender, RoutedEventArgs e) => Rafraichir();

    private async void TracerLaZone(object sender, RoutedEventArgs e)
    {
        // La fenêtre s'efface le temps du tracé, pour qu'on voie ce qu'elle cachait.
        WindowState = WindowState.Minimized;
        await Task.Delay(300);
        var choix = new ChoixDeZone();
        if (choix.ShowDialog() == true && choix.Resultat is { } zone) _zoneTracee = zone;
        WindowState = WindowState.Normal;
        Activate();
        MontrerLaZone();
        Rafraichir();
    }

    private void MontrerLaZone() =>
        TexteZone.Text = _zoneTracee is { } z ? $"{z.Dimensions}, à {z.X} ; {z.Y} du coin de l'écran" : "Aucune zone tracée";

    /// <summary>La zone à filmer d'après la source choisie, null s'il en manque une (pas de zone tracée, fenêtre fermée…).</summary>
    private Zone? ZoneChoisie()
    {
        if (ChoixZone.IsChecked == true) return _zoneTracee;
        if (ChoixFenetre.IsChecked == true) return ListeFenetres.SelectedItem is FenetreOuverte f ? Ecrans.ZoneDe(f) : null;
        return ListeEcrans.SelectedItem is Ecran ecran ? ecran.Zone : Ecrans.BureauEntier();
    }

    private string NomDeLaSource() =>
        ChoixZone.IsChecked == true ? "la zone" : ChoixFenetre.IsChecked == true ? "la fenêtre" : "l'écran";

    // ------------------------------------------------------------------ son, format, dossier

    private void ChangerDeSon(object? sender, RoutedEventArgs? e)
    {
        if (TexteSon is null) return;
        var micro = PisteWasapi.NomDuMicro();
        var sortie = PisteWasapi.NomDeLaSortie();
        ChoixMicro.IsEnabled = ChoixLesDeux.IsEnabled = micro is not null;
        if (micro is null && (ChoixMicro.IsChecked == true || ChoixLesDeux.IsChecked == true)) ChoixSonPc.IsChecked = true;
        TexteSon.Text =
            ChoixSansSon.IsChecked == true ? "Une vidéo muette" :
            ChoixMicro.IsChecked == true ? micro ?? "" :
            ChoixLesDeux.IsChecked == true ? $"{sortie ?? "PC"} + {micro}" :
            sortie ?? "Aucune sortie son trouvée";
        TexteSon.ToolTip = micro is null ? "Aucun micro branché" : TexteSon.Text;
    }

    private void ChangerDeFormat(object? sender, RoutedEventArgs? e)
    {
        if (TexteFormat is null) return;
        var gif = ChoixGif.IsChecked == true;
        foreach (var t in new[] { ChoixSansSon, ChoixSonPc, ChoixMicro, ChoixLesDeux }) t.Opacity = gif ? 0.4 : 1;
        TexteFormat.Text = gif ? "Muet, 15 images par seconde" : "Se lit partout";
        TexteSon.Visibility = gif ? Visibility.Hidden : Visibility.Visible;
    }

    private void ChoisirLeDossier(object sender, RoutedEventArgs e)
    {
        var dialogue = new Microsoft.Win32.OpenFolderDialog { Title = "Où ranger les enregistrements", InitialDirectory = Directory.Exists(_dossier) ? _dossier : "" };
        if (dialogue.ShowDialog(this) != true) return;
        _dossier = dialogue.FolderName;
        MontrerLeDossier();
        RetenirLesReglages();
    }

    private void MontrerLeDossier()
    {
        TexteDossier.Text = _dossier;
        TexteDossier.ToolTip = _dossier;
    }

    private void RetenirLesReglages()
    {
        _reglages.Mettre("dossier", _dossier);
        _reglages.Mettre("zone", _zoneTracee);
        _reglages.Mettre("source", ChoixZone.IsChecked == true ? "zone" : ChoixFenetre.IsChecked == true ? "fenetre" : "ecran");
        _reglages.Mettre("ecran", Math.Max(0, ListeEcrans.SelectedIndex).ToString());
        _reglages.Mettre("son", ChoixSansSon.IsChecked == true ? "aucun" : ChoixMicro.IsChecked == true ? "micro" : ChoixLesDeux.IsChecked == true ? "les-deux" : "pc");
        _reglages.Mettre("format", ChoixGif.IsChecked == true ? "gif" : "mp4");
        _reglages.Mettre("images", Choix60.IsChecked == true ? "60" : "30");
        _reglages.Mettre("depart", ChoixToutDeSuite.IsChecked == true ? "tout-de-suite" : "decompte");
        _reglages.Enregistrer();
    }

    // ------------------------------------------------------------------ enregistrement

    private async void LancerOuArreter(object? sender, RoutedEventArgs? e)
    {
        switch (_etat)
        {
            case Etat.Repos: await Demarrer(); break;
            case Etat.Decompte: _decompte?.Cancel(); break;
            case Etat.Enregistre or Etat.EnPause: await Terminer(); break;
        }
    }

    private void ArreterDepuisLaVignette(object? sender, EventArgs e) => LancerOuArreter(null, null);

    private async Task Demarrer()
    {
        if (_ffmpeg is null) return;
        var zone = ZoneChoisie();
        if (zone is not { } z || z.Paire().EstVide)
        {
            TexteEtat.Text = ChoixZone.IsChecked == true ? "Trace d'abord la zone à enregistrer." : $"Impossible de trouver {NomDeLaSource()} à enregistrer.";
            if (ChoixZone.IsChecked == true) TracerLaZone(this, new RoutedEventArgs());
            return;
        }
        RetenirLesReglages();
        Resultat.Visibility = Visibility.Collapsed;
        var gif = ChoixGif.IsChecked == true;
        var images = Choix60.IsChecked == true ? 60 : 30;
        var lectures = Ecrans.FaconsDeLire(z, _ecrans).Select(l =>
        {
            var (entree, filtre) = Commandes.Entree(l, images);
            return (l.Moteur == Moteur.Duplication ? "la duplication du bureau" : "GDI", entree, filtre);
        }).ToList();
        var sons = new List<Func<IPisteSon>>();
        if (!gif && (ChoixSonPc.IsChecked == true || ChoixLesDeux.IsChecked == true)) sons.Add(() => new PisteWasapi(sonDuPc: true));
        if (!gif && (ChoixMicro.IsChecked == true || ChoixLesDeux.IsChecked == true)) sons.Add(() => new PisteWasapi(sonDuPc: false));
        var travail = Path.Combine(Outils.Dossier, "en-cours", DateTime.Now.ToString("yyyyMMdd-HHmmss"));

        // Le compte à rebours, dans la fenêtre. Un nouveau clic l'annule.
        if (ChoixDecompte.IsChecked == true)
        {
            _etat = Etat.Decompte;
            _decompte = new CancellationTokenSource();
            Rafraichir();
            try
            {
                for (var n = 3; n > 0; n--)
                {
                    TexteChrono.Text = n.ToString();
                    TexteEtat.Text = $"Départ dans {n} s… (clic pour annuler)";
                    await Task.Delay(1000, _decompte.Token);
                }
            }
            catch (TaskCanceledException)
            {
                _etat = Etat.Repos;
                TexteChrono.Text = "00:00";
                TexteEtat.Text = "Départ annulé";
                Rafraichir();
                return;
            }
        }

        // La fenêtre se range, pour ne pas être dans l'image.
        WindowState = WindowState.Minimized;
        await Task.Delay(400);
        Ecrire($"Enregistrement de {NomDeLaSource()} : {z.Dimensions} à {z.X} ; {z.Y}, {images} images par seconde" +
               (sons.Count == 0 ? ", sans son." : "."));
        _enregistreur = new Enregistreur(_ffmpeg, lectures, images, sons, travail, ligne => Dispatcher.InvokeAsync(() => Ecrire(ligne)));
        _etat = Etat.Enregistre;
        Rafraichir();
        try
        {
            await _enregistreur.Commencer();
        }
        catch (Exception x) when (x is InvalidOperationException or IOException or Win32Exception)
        {
            _enregistreur.Abandonner();
            _enregistreur = null;
            _etat = Etat.Repos;
            WindowState = WindowState.Normal;
            Activate();
            Echec(x.Message);
            return;
        }
        _debut = DateTime.Now;
        _minuteur.Start();
        TexteEtat.Text = $"Enregistrement de {NomDeLaSource()}";
        Rafraichir();
    }

    private async void BasculerLaPause(object? sender, EventArgs? e)
    {
        if (_enregistreur is null) return;
        if (_etat == Etat.Enregistre)
        {
            _etat = Etat.Assemble;   // le temps de fermer le morceau, aucun autre clic
            Rafraichir();
            await _enregistreur.Pause();
            _etat = Etat.EnPause;
            TexteEtat.Text = "En pause. Reprendre continue dans le même fichier.";
        }
        else if (_etat == Etat.EnPause)
        {
            _etat = Etat.Assemble;
            Rafraichir();
            if (WindowState != WindowState.Minimized)
            {
                WindowState = WindowState.Minimized;
                await Task.Delay(400);
            }
            try
            {
                await _enregistreur.Commencer();
                _etat = Etat.Enregistre;
                TexteEtat.Text = $"Enregistrement de {NomDeLaSource()}";
            }
            catch (Exception x) when (x is InvalidOperationException or IOException or Win32Exception)
            {
                _etat = Etat.EnPause;
                WindowState = WindowState.Normal;
                Echec(x.Message);
            }
        }
        MontrerLeChrono();
        Rafraichir();
        if (_fermerEnsuite) await Terminer();
    }

    private async Task Terminer()
    {
        if (_enregistreur is null) return;
        var enregistreur = _enregistreur;
        _etat = Etat.Assemble;
        _minuteur.Stop();
        WindowState = WindowState.Normal;
        Activate();
        TexteEtat.Text = "Assemblage du fichier…";
        Barre.Value = 0;
        Barre.Visibility = Visibility.Visible;
        Rafraichir();
        var gif = ChoixGif.IsChecked == true;
        try
        {
            Directory.CreateDirectory(_dossier);
            var sortie = Commandes.NomLibre(_dossier, "Enregistrement", _debut, gif ? ".gif" : ".mp4");
            var duree = enregistreur.Duree;
            await enregistreur.Terminer(gif ? Format.Gif : Format.Mp4, sortie, new Progress<double>(p => Barre.Value = p));
            _dernierFichier = sortie;
            TexteChrono.Text = Commandes.Chrono(duree);
            TexteEtat.Text = "Enregistré";
            TexteResultat.Text = $"{Path.GetFileName(sortie)} · {Commandes.Chrono(duree)} · {Commandes.Lisible(new FileInfo(sortie).Length)}";
            TexteResultat.ToolTip = sortie;
            Resultat.Visibility = Visibility.Visible;
            Ecrire($"Fichier prêt : {sortie}");
        }
        catch (Exception x) when (x is InvalidOperationException or IOException or UnauthorizedAccessException or Win32Exception)
        {
            Echec(x.Message);
        }
        finally
        {
            _enregistreur = null;
            _etat = Etat.Repos;
            Barre.Visibility = Visibility.Collapsed;
            TexteTaille.Text = "";
            Rafraichir();
        }
        if (_fermerEnsuite) Close();
    }

    /// <summary>Abandonner jette l'enregistrement : il faut cliquer deux fois, à trois secondes d'écart au plus.</summary>
    private async void Abandonner(object sender, RoutedEventArgs e)
    {
        if (_enregistreur is null) return;
        if (!_abandonDemande)
        {
            _abandonDemande = true;
            BoutonAnnuler.Content = "Tout jeter ?";
            BoutonAnnuler.Foreground = (Brush)FindResource("Alerte");
            await Task.Delay(3000);
            _abandonDemande = false;
            BoutonAnnuler.Content = "Abandonner";
            BoutonAnnuler.Foreground = (Brush)FindResource("TexteDoux");
            return;
        }
        _abandonDemande = false;
        BoutonAnnuler.Content = "Abandonner";
        BoutonAnnuler.Foreground = (Brush)FindResource("TexteDoux");
        _minuteur.Stop();
        _enregistreur.Abandonner();
        _enregistreur = null;
        _etat = Etat.Repos;
        TexteChrono.Text = "00:00";
        TexteTaille.Text = "";
        TexteEtat.Text = "Enregistrement abandonné, rien n'a été gardé";
        Ecrire("Enregistrement abandonné.");
        Rafraichir();
    }

    private void MontrerLeChrono()
    {
        if (_enregistreur is null) return;
        TexteChrono.Text = Commandes.Chrono(_enregistreur.Duree);
        TexteTaille.Text = Commandes.Lisible(_enregistreur.Taille);
        Title = $"{(_etat == Etat.EnPause ? "Pause" : "●")} {TexteChrono.Text} · Record Everything";
    }

    // ------------------------------------------------------------------ image

    private async void PrendreUneImage(object? sender, RoutedEventArgs? e)
    {
        if (_ffmpeg is null || _etat is Etat.Decompte or Etat.Assemble) return;
        if (ZoneChoisie() is not { } zone || zone.Paire().EstVide)
        {
            TexteEtat.Text = ChoixZone.IsChecked == true ? "Trace d'abord la zone." : $"Impossible de trouver {NomDeLaSource()}.";
            return;
        }
        // Hors enregistrement, la fenêtre s'efface un instant pour ne pas être sur l'image.
        var rangee = WindowState == WindowState.Minimized;
        if (!rangee)
        {
            WindowState = WindowState.Minimized;
            await Task.Delay(400);
        }
        try
        {
            Directory.CreateDirectory(_dossier);
            var sortie = Commandes.NomLibre(_dossier, "Capture", DateTime.Now, ".png", avecSecondes: true);
            var (code, fin) = await Enregistreur.Executer(_ffmpeg, Commandes.Image(zone, sortie));
            if (code != 0 || !File.Exists(sortie)) throw new IOException("L'image n'a pas pu être prise. " + fin.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault());
            Ecrire($"Image : {sortie}");
            if (_etat == Etat.Repos)
            {
                _dernierFichier = sortie;
                TexteResultat.Text = $"{Path.GetFileName(sortie)} · {zone.Dimensions} · {Commandes.Lisible(new FileInfo(sortie).Length)}";
                TexteResultat.ToolTip = sortie;
                Resultat.Visibility = Visibility.Visible;
                TexteEtat.Text = "Image enregistrée";
            }
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Echec(x.Message);
        }
        finally
        {
            if (!rangee)
            {
                WindowState = WindowState.Normal;
                Activate();
            }
        }
    }

    // ------------------------------------------------------------------ affichage

    private void Rafraichir()
    {
        if (BoutonLancer is null) return;
        var actif = _etat is Etat.Enregistre or Etat.EnPause;
        Reglages.IsEnabled = _etat == Etat.Repos;
        Reglages.Opacity = _etat == Etat.Repos ? 1 : 0.5;   // les touches n'ont pas d'aspect grisé à elles
        BoutonLancer.IsEnabled = _ffmpeg is not null && _etat != Etat.Assemble;
        TexteLancer.Text = _etat switch
        {
            Etat.Decompte => "Annuler",
            Etat.Enregistre or Etat.EnPause => "Arrêter",
            Etat.Assemble => "Patience…",
            _ => "Enregistrer",
        };
        // Un rond pour enregistrer, un carré pour arrêter.
        SigneLancer.Data = Geometry.Parse(actif ? "M0,0 H11 V11 H0 Z" : "M6,0 A6,6 0 1 1 5.99,0 Z");
        SigneLancer.Visibility = _etat == Etat.Decompte || _etat == Etat.Assemble ? Visibility.Collapsed : Visibility.Visible;
        BoutonPause.Visibility = BoutonAnnuler.Visibility = actif || _etat == Etat.Assemble && _enregistreur is not null && Barre.Visibility != Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        BoutonPause.IsEnabled = BoutonAnnuler.IsEnabled = actif;
        TextePause.Text = _etat == Etat.EnPause ? "Reprendre" : "Pause";
        SignePause.Data = Geometry.Parse(_etat == Etat.EnPause ? "M0,0 L10,6 L0,12 Z" : "M0,0 H4 V12 H0 Z M7,0 H11 V12 H7 Z");
        BoutonImage.IsEnabled = _ffmpeg is not null && _etat is Etat.Repos or Etat.Enregistre or Etat.EnPause;
        Voyant.Fill = (Brush)FindResource(_etat switch
        {
            Etat.Enregistre => "Enregistre",
            Etat.EnPause => "Signal",
            _ => "Filet",
        });

        // La barre des tâches : rouge pendant l'enregistrement, jaune en pause, avec Pause et Arrêter sur la vignette.
        BarreDesTaches.ProgressState = _etat switch
        {
            Etat.Enregistre => TaskbarItemProgressState.Error,
            Etat.EnPause => TaskbarItemProgressState.Paused,
            Etat.Assemble when Barre.Visibility == Visibility.Visible => TaskbarItemProgressState.Normal,
            _ => TaskbarItemProgressState.None,
        };
        BarreDesTaches.ProgressValue = _etat is Etat.Enregistre or Etat.EnPause ? 1 : Barre.Value;
        VignettePause.Visibility = VignetteArret.Visibility = actif ? Visibility.Visible : Visibility.Collapsed;
        VignettePause.Description = _etat == Etat.EnPause ? "Reprendre (Ctrl+Alt+P)" : "Pause (Ctrl+Alt+P)";
        if (!actif) Title = "Record Everything";
    }

    private void Echec(string message)
    {
        TexteEtat.Text = message;
        Ecrire(message);
        Journal.Visibility = Visibility.Visible;
    }

    private void Ecrire(string ligne)
    {
        Journal.AppendText($"{DateTime.Now:HH:mm:ss}  {ligne}\n");
        Journal.ScrollToEnd();
    }

    private void BasculerLeJournal(object sender, RoutedEventArgs e) =>
        Journal.Visibility = Journal.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void OuvrirLeResultat(object sender, RoutedEventArgs e)
    {
        if (_dernierFichier is null || !File.Exists(_dernierFichier)) return;
        using var _ = Process.Start(new ProcessStartInfo(_dernierFichier) { UseShellExecute = true });
    }

    private void MontrerLeResultat(object sender, RoutedEventArgs e)
    {
        if (_dernierFichier is null || !File.Exists(_dernierFichier)) return;
        using var _ = Process.Start("explorer.exe", $"/select,\"{_dernierFichier}\"");
    }

    /// <summary>Fermer pendant un enregistrement le termine d'abord : rien n'est perdu.</summary>
    private void FermerProprement(object? sender, CancelEventArgs e)
    {
        if (_etat is Etat.Enregistre or Etat.EnPause)
        {
            e.Cancel = true;
            _fermerEnsuite = true;
            _ = Terminer();
            return;
        }
        if (_etat == Etat.Assemble)
        {
            e.Cancel = true;
            _fermerEnsuite = true;
            return;
        }
        _decompte?.Cancel();
        RetenirLesReglages();
        if (_source is not null)
        {
            var poignee = _source.Handle;
            UnregisterHotKey(poignee, RaccourciEnregistrer);
            UnregisterHotKey(poignee, RaccourciPause);
            UnregisterHotKey(poignee, RaccourciImage);
        }
    }
}

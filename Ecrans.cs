using System.Runtime.InteropServices;
using System.Text;

namespace RecordEverything;

/// <summary>Un écran branché. Sortie : son numéro pour la duplication du bureau, null si elle ne peut pas le lire.</summary>
public sealed record Ecran(string Nom, Zone Zone, bool Principal, int? Sortie)
{
    public override string ToString() => $"{Nom} · {Zone.Dimensions}{(Principal ? " (principal)" : "")}";
}

/// <summary>Une fenêtre ouverte qu'on peut filmer.</summary>
public sealed record FenetreOuverte(IntPtr Poignee, string Titre)
{
    public override string ToString() => Titre;
}

/// <summary>
/// Ce que Windows dit des écrans et des fenêtres, en pixels réels (l'appli est « consciente de l'échelle », voir
/// app.manifest). Et la règle qui décide comment lire une zone.
/// </summary>
public static class Ecrans
{
    /// <summary>Les écrans, le principal d'abord.</summary>
    public static List<Ecran> Lister()
    {
        var sorties = SortiesDeLaDuplication();
        var liste = new List<(IntPtr Poignee, Zone Zone, bool Principal)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (moniteur, _, _, _) =>
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(moniteur, ref info))
                liste.Add((moniteur, Vers(info.rcMonitor), (info.dwFlags & 1) != 0));
            return true;
        }, IntPtr.Zero);
        return liste
            .OrderByDescending(e => e.Principal).ThenBy(e => e.Zone.X).ThenBy(e => e.Zone.Y)
            .Select((e, i) => new Ecran($"Écran {i + 1}", e.Zone, e.Principal,
                                         sorties.TryGetValue(e.Poignee, out var s) ? s : null))
            .ToList();
    }

    /// <summary>
    /// Comment lire cette zone, de la façon la plus rapide à la plus sûre. La duplication du bureau ne lit qu'un écran
    /// de la carte graphique principale : une zone à cheval sur deux écrans, ou sur un écran branché à l'autre carte,
    /// passe par GDI seulement.
    /// </summary>
    public static List<Lecture> FaconsDeLire(Zone zone, IEnumerable<Ecran> ecrans)
    {
        var facons = new List<Lecture>();
        var ecran = ecrans.FirstOrDefault(e => e.Zone.Contient(zone));
        if (ecran?.Sortie is { } sortie)
            facons.Add(new Lecture(Moteur.Duplication, zone, sortie,
                                   new Zone(zone.X - ecran.Zone.X, zone.Y - ecran.Zone.Y, zone.Largeur, zone.Hauteur)));
        facons.Add(new Lecture(Moteur.Gdi, zone));
        return facons;
    }

    /// <summary>Le bureau entier, tous écrans réunis.</summary>
    public static Zone BureauEntier() =>
        new(GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));

    /// <summary>Les fenêtres qu'on voit, dans l'ordre de la pile (la plus en avant d'abord), sans celle-ci.</summary>
    public static List<FenetreOuverte> Fenetres(IntPtr aExclure)
    {
        var liste = new List<FenetreOuverte>();
        EnumWindows((h, _) =>
        {
            if (h == aExclure || !IsWindowVisible(h)) return true;
            if ((GetWindowLongPtr(h, -20).ToInt64() & 0x80) != 0) return true;        // WS_EX_TOOLWINDOW
            if (DwmGetWindowAttribute(h, 14, out int cachee, 4) == 0 && cachee != 0) return true;   // DWMWA_CLOAKED
            var longueur = GetWindowTextLength(h);
            if (longueur == 0) return true;
            var titre = new StringBuilder(longueur + 1);
            GetWindowText(h, titre, titre.Capacity);
            var t = titre.ToString().Trim();
            if (t.Length == 0 || t == "Program Manager") return true;
            liste.Add(new FenetreOuverte(h, t));
            return true;
        }, IntPtr.Zero);
        return liste;
    }

    /// <summary>
    /// La zone d'une fenêtre, sans son ombre, ramenée au bureau visible. La fenêtre est d'abord rouverte si elle était
    /// réduite, puis passée devant les autres.
    /// </summary>
    public static Zone? ZoneDe(FenetreOuverte fenetre)
    {
        if (!IsWindow(fenetre.Poignee)) return null;
        if (IsIconic(fenetre.Poignee)) ShowWindow(fenetre.Poignee, 9);   // SW_RESTORE
        SetForegroundWindow(fenetre.Poignee);
        if (DwmGetWindowAttribute(fenetre.Poignee, 9, out RECT r, Marshal.SizeOf<RECT>()) != 0 &&   // DWMWA_EXTENDED_FRAME_BOUNDS
            !GetWindowRect(fenetre.Poignee, out r)) return null;
        var zone = Vers(r).Inter(BureauEntier());
        return zone.EstVide ? null : zone;
    }

    /// <summary>La position de la souris en pixels réels.</summary>
    public static (int X, int Y) Souris()
    {
        GetCursorPos(out var p);
        return (p.X, p.Y);
    }

    private static Zone Vers(RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    // -------------------------------------------------------------- duplication du bureau (DXGI)

    /// <summary>
    /// Les écrans que la duplication du bureau de ffmpeg (ddagrab) sait lire, avec leur numéro. ffmpeg prend la carte
    /// graphique par défaut, la première que DXGI énumère : seuls ses écrans comptent.
    /// </summary>
    private static Dictionary<IntPtr, int> SortiesDeLaDuplication()
    {
        var sorties = new Dictionary<IntPtr, int>();
        try
        {
            var id = typeof(IDXGIFactory1).GUID;
            if (CreateDXGIFactory1(ref id, out var fabrique) != 0) return sorties;
            if (fabrique.EnumAdapters1(0, out var carte) != 0) return sorties;
            for (uint i = 0; carte.EnumOutputs(i, out var sortie) == 0; i++)
            {
                if (sortie.GetDesc(out var desc) == 0 && desc.AttachedToDesktop != 0) sorties[desc.Monitor] = (int)i;
                Marshal.ReleaseComObject(sortie);
            }
            Marshal.ReleaseComObject(carte);
            Marshal.ReleaseComObject(fabrique);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or DllNotFoundException or EntryPointNotFoundException)
        {
            // Pas de DXGI : tout passera par GDI.
        }
        return sorties;
    }

    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
        [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1 carte);
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        [PreserveSig] int EnumOutputs(uint index, out IDXGIOutput sortie);
    }

    [ComImport, Guid("ae02eedb-c735-4690-8d52-5a8dc20213aa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIOutput
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        [PreserveSig] int GetDesc(out DXGI_OUTPUT_DESC desc);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_OUTPUT_DESC
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public RECT DesktopCoordinates;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
    }

    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid id, out IDXGIFactory1 fabrique);

    // -------------------------------------------------------------- Win32

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    private delegate bool RappelMoniteur(IntPtr moniteur, IntPtr dc, IntPtr rect, IntPtr donnee);
    private delegate bool RappelFenetre(IntPtr fenetre, IntPtr donnee);

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, RappelMoniteur rappel, IntPtr donnee);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr moniteur, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool EnumWindows(RappelFenetre rappel, IntPtr donnee);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr fenetre);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr fenetre);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr fenetre);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr fenetre, int commande);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr fenetre);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr fenetre, out RECT rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtr(IntPtr fenetre, int index);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr fenetre);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr fenetre, StringBuilder texte, int taille);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr fenetre, int attribut, out int valeur, int taille);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr fenetre, int attribut, out RECT valeur, int taille);
}

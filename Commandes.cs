using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace RecordEverything;

/// <summary>Un rectangle en pixels réels de l'écran (coordonnées du bureau entier, qui peuvent être négatives).</summary>
public readonly record struct Zone(int X, int Y, int Largeur, int Hauteur)
{
    public int Droite => X + Largeur;
    public int Bas => Y + Hauteur;
    public bool EstVide => Largeur <= 0 || Hauteur <= 0;

    /// <summary>
    /// La même zone aux dimensions paires (l'encodeur H.264 l'exige), rognée d'un pixel au plus de chaque côté.
    /// </summary>
    public Zone Paire() => this with { Largeur = Largeur & ~1, Hauteur = Hauteur & ~1 };

    public bool Contient(Zone autre) => autre.X >= X && autre.Y >= Y && autre.Droite <= Droite && autre.Bas <= Bas;

    public Zone Inter(Zone autre)
    {
        int x = Math.Max(X, autre.X), y = Math.Max(Y, autre.Y);
        int d = Math.Min(Droite, autre.Droite), b = Math.Min(Bas, autre.Bas);
        return d <= x || b <= y ? default : new Zone(x, y, d - x, b - y);
    }

    /// <summary>« 1920 × 1080 »</summary>
    public string Dimensions => $"{Largeur} × {Hauteur}";
}

/// <summary>Comment ffmpeg lit l'écran.</summary>
public enum Moteur
{
    /// <summary>La duplication du bureau de Windows (ddagrab) : rapide, la carte graphique fait le travail.</summary>
    Duplication,
    /// <summary>L'ancienne copie d'écran GDI (gdigrab) : marche partout, mais lente sur certains portables.</summary>
    Gdi,
}

/// <summary>Une façon de lire l'écran pour une zone donnée.</summary>
/// <param name="Sortie">Pour la duplication : le numéro de l'écran pour DXGI, et la zone relative à cet écran.</param>
public sealed record Lecture(Moteur Moteur, Zone Zone, int Sortie = 0, Zone? ZoneDansLaSortie = null);

public enum Format { Mp4, Gif }

/// <summary>
/// Les lignes de commande de ffmpeg et la lecture de ce qu'il répond. Rien ici ne touche l'écran ni le disque, d'où
/// les tests.
/// </summary>
public static class Commandes
{
    /// <summary>
    /// L'entrée vidéo, et le filtre qui va avec (la duplication rend des images dans la carte graphique, il faut les
    /// rapatrier).
    /// </summary>
    public static (List<string> Entree, string? Filtre) Entree(Lecture lecture, int imagesParSeconde)
    {
        var z = lecture.Zone.Paire();
        if (lecture.Moteur == Moteur.Duplication)
        {
            var dans = (lecture.ZoneDansLaSortie ?? new Zone(0, 0, z.Largeur, z.Hauteur)).Paire();
            var source = string.Create(CultureInfo.InvariantCulture,
                $"ddagrab=output_idx={lecture.Sortie}:framerate={imagesParSeconde}:draw_mouse=1:offset_x={dans.X}:offset_y={dans.Y}:video_size={dans.Largeur}x{dans.Hauteur}");
            return (["-f", "lavfi", "-i", source], "hwdownload,format=bgra");
        }
        return ([
            "-f", "gdigrab", "-framerate", imagesParSeconde.ToString(CultureInfo.InvariantCulture), "-draw_mouse", "1",
            "-offset_x", z.X.ToString(CultureInfo.InvariantCulture), "-offset_y", z.Y.ToString(CultureInfo.InvariantCulture),
            "-video_size", $"{z.Largeur}x{z.Hauteur}", "-i", "desktop",
        ], null);
    }

    /// <summary>
    /// Un morceau d'enregistrement : l'entrée telle quelle, encodée vite (preset ultrafast) pour ne pas perdre
    /// d'images, dans un MKV qui reste lisible même si tout s'arrête net. On l'arrête en écrivant « q » sur son entrée.
    /// </summary>
    public static List<string> Morceau(IEnumerable<string> entree, string? filtre, int imagesParSeconde, string sortie)
    {
        // Pas de -nostdin : ffmpeg doit lire le « q » qui l'arrête proprement.
        var a = new List<string> { "-hide_banner", "-y" };
        a.AddRange(entree);
        if (filtre is not null) a.AddRange(["-vf", filtre]);
        a.AddRange([
            // zerolatency : chaque image est écrite dès qu'elle arrive. Sans lui, x264 en garde une réserve (une par fil
            // de calcul) avant d'écrire la première, et sur un écran lent (GDI à 4 images par seconde) rien ne sort
            // pendant plusieurs secondes : l'appli croyait l'écran illisible (vu le 03/12/2026).
            "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-crf", "20", "-pix_fmt", "yuv420p",
            "-g", (imagesParSeconde * 2).ToString(CultureInfo.InvariantCulture),
            "-an", sortie,
        ]);
        return a;
    }

    /// <summary>Une seule image de la zone, en PNG. Toujours par GDI : la vitesse ne compte pas pour une image.</summary>
    public static List<string> Image(Zone zone, string sortie)
    {
        var (entree, _) = Entree(new Lecture(Moteur.Gdi, zone), 1);
        return ["-hide_banner", "-nostdin", "-y", .. entree, "-frames:v", "1", "-update", "1", sortie];
    }

    /// <summary>Le fichier de liste du démultiplexeur « concat » de ffmpeg.</summary>
    public static string ListeDeConcat(IEnumerable<string> fichiers)
    {
        var texte = new StringBuilder("ffconcat version 1.0\n");
        foreach (var f in fichiers) texte.Append("file '").Append(f.Replace("\\", "/").Replace("'", "'\\''")).Append("'\n");
        return texte.ToString();
    }

    /// <summary>
    /// Le son d'un morceau : une piste (son du PC ou micro) enregistrée à côté de la vidéo.
    /// </summary>
    /// <param name="Decalage">Ce qu'il faut couper au début pour tomber sur la première image (le son démarre avant ffmpeg).</param>
    public sealed record Piste(string Fichier, TimeSpan Decalage);

    /// <summary>Un morceau entre deux pauses : sa vidéo, sa durée et ses pistes de son.</summary>
    public sealed record MorceauFini(string Video, TimeSpan Duree, IReadOnlyList<Piste> Pistes);

    /// <summary>
    /// Ce que le son a d'avance sur l'image. Les deux s'arrêtent au même instant, donc l'écart des durées est le
    /// retard pris par ffmpeg au démarrage.
    /// </summary>
    public static TimeSpan Decalage(TimeSpan dureeDuSon, TimeSpan dureeDeLaVideo) =>
        dureeDuSon > dureeDeLaVideo ? dureeDuSon - dureeDeLaVideo : TimeSpan.Zero;

    /// <summary>
    /// Recolle les morceaux en un MP4 : la vidéo par le démultiplexeur concat (sans réencoder), le son de chaque morceau
    /// recalé, mélangé (PC et micro), allongé de silence ou coupé à la durée exacte de sa vidéo, puis mis bout à bout.
    /// </summary>
    public static List<string> Assembler(string listeVideo, IReadOnlyList<MorceauFini> morceaux, string sortie)
    {
        var a = new List<string> { "-hide_banner", "-nostdin", "-y", "-f", "concat", "-safe", "0", "-i", listeVideo };
        var avecSon = morceaux.Any(m => m.Pistes.Count > 0);
        if (!avecSon)
        {
            a.AddRange(["-map", "0:v", "-c", "copy", "-movflags", "+faststart", sortie]);
            return a;
        }

        var graphe = new StringBuilder();
        var entree = 1;
        var parties = new List<string>();
        for (var i = 0; i < morceaux.Count; i++)
        {
            var m = morceaux[i];
            var duree = Secondes(m.Duree);
            var etiquettes = new List<string>();
            foreach (var piste in m.Pistes)
            {
                a.AddRange(["-i", piste.Fichier]);
                var e = $"s{i}_{etiquettes.Count}";
                graphe.Append(CultureInfo.InvariantCulture,
                    $"[{entree}:a]atrim=start={Secondes(piste.Decalage)},asetpts=PTS-STARTPTS,aresample=48000,apad,atrim=end={duree}[{e}];");
                etiquettes.Add(e);
                entree++;
            }
            var p = $"m{i}";
            if (etiquettes.Count == 0)
                graphe.Append(CultureInfo.InvariantCulture, $"anullsrc=r=48000:cl=stereo,atrim=end={duree}[{p}];");
            else if (etiquettes.Count == 1)
                graphe.Append(CultureInfo.InvariantCulture, $"[{etiquettes[0]}]anull[{p}];");
            else
                graphe.Append(CultureInfo.InvariantCulture,
                    $"{string.Concat(etiquettes.Select(x => $"[{x}]"))}amix=inputs={etiquettes.Count}:normalize=0:duration=longest[{p}];");
            parties.Add(p);
        }
        graphe.Append(string.Concat(parties.Select(x => $"[{x}]"))).Append(CultureInfo.InvariantCulture, $"concat=n={parties.Count}:v=0:a=1[son]");
        a.AddRange([
            "-filter_complex", graphe.ToString(), "-map", "0:v", "-map", "[son]",
            "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-shortest", "-movflags", "+faststart", sortie,
        ]);
        return a;
    }

    /// <summary>
    /// Un GIF animé depuis les morceaux : 15 images par seconde, 960 px de large au plus, palette calculée sur la vidéo
    /// elle-même pour des couleurs propres.
    /// </summary>
    public static List<string> Gif(string listeVideo, string sortie) =>
    [
        "-hide_banner", "-nostdin", "-y", "-f", "concat", "-safe", "0", "-i", listeVideo,
        "-vf", "fps=15,scale='min(960,iw)':-2:flags=lanczos,split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4:diff_mode=rectangle",
        "-loop", "0", sortie,
    ];

    private static string Secondes(TimeSpan t) => t.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture);

    private static readonly Regex Temps = new(@"time=\s*(\d+):(\d{2}):(\d{2}(?:\.\d+)?)", RegexOptions.Compiled);
    private static readonly Regex Images = new(@"frame=\s*(\d+)", RegexOptions.Compiled);

    /// <summary>Le temps écrit dans une ligne d'avancement de ffmpeg (« time=00:00:04.10 »), null s'il n'y en a pas.</summary>
    public static TimeSpan? LireTemps(string ligne)
    {
        var m = Temps.Matches(ligne);
        if (m.Count == 0) return null;
        var d = m[^1];
        return TimeSpan.FromHours(int.Parse(d.Groups[1].Value, CultureInfo.InvariantCulture))
             + TimeSpan.FromMinutes(int.Parse(d.Groups[2].Value, CultureInfo.InvariantCulture))
             + TimeSpan.FromSeconds(double.Parse(d.Groups[3].Value, CultureInfo.InvariantCulture));
    }

    /// <summary>Le nombre d'images déjà écrites (« frame=  123 »), null s'il n'y en a pas.</summary>
    public static int? LireImages(string ligne)
    {
        var m = Images.Matches(ligne);
        return m.Count == 0 ? null : int.Parse(m[^1].Groups[1].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>« Enregistrement du 03-12-2026 à 10h15.mp4 », numéroté s'il existe déjà.</summary>
    public static string NomLibre(string dossier, string debut, DateTime quand, string extension, bool avecSecondes = false)
    {
        var heure = avecSecondes ? quand.ToString("HH'h'mm'm'ss", CultureInfo.InvariantCulture) : quand.ToString("HH'h'mm", CultureInfo.InvariantCulture);
        var base_ = $"{debut} du {quand:dd-MM-yyyy} à {heure}";
        var chemin = Path.Combine(dossier, base_ + extension);
        for (var n = 2; File.Exists(chemin); n++) chemin = Path.Combine(dossier, $"{base_} ({n}){extension}");
        return chemin;
    }

    /// <summary>« 00:04:07 » ou « 1:02:03 »</summary>
    public static string Chrono(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

    /// <summary>« 156 Mo »</summary>
    public static string Lisible(long octets)
    {
        const double Mo = 1024 * 1024;
        if (octets >= 1024 * Mo) return string.Create(CultureInfo.GetCultureInfo("fr-FR"), $"{octets / (1024 * Mo):0.0} Go");
        if (octets >= 10 * Mo) return $"{octets / Mo:0} Mo";
        if (octets >= Mo) return string.Create(CultureInfo.GetCultureInfo("fr-FR"), $"{octets / Mo:0.0} Mo");
        return $"{Math.Max(1, octets / 1024)} Ko";
    }
}

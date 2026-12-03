using System.Diagnostics;
using System.IO;
using System.Text;

namespace RecordEverything;

/// <summary>
/// Un enregistrement, du premier clic au fichier fini. ffmpeg ne sait pas faire de pause : chaque pause ferme un
/// morceau, la reprise en ouvre un autre, et tout est recollé à la fin. Les pistes de son tournent à côté, morceau
/// par morceau, et sont recalées sur l'image au moment de recoller.
/// </summary>
/// <param name="lectures">Les façons de lire l'écran, de la préférée à la plus sûre. La première qui donne une image est gardée.</param>
/// <param name="sons">De quoi créer chaque piste de son (le PC, le micro), une par morceau.</param>
public sealed class Enregistreur(
    string ffmpeg,
    IReadOnlyList<(string Nom, List<string> Entree, string? Filtre)> lectures,
    int imagesParSeconde,
    IReadOnlyList<Func<IPisteSon>> sons,
    string dossierDeTravail,
    Action<string> journal)
{
    private readonly List<Commandes.MorceauFini> _finis = [];
    private int _lecture;
    private Courant? _courant;

    /// <summary>Le délai laissé à une façon de lire l'écran pour donner sa première image.</summary>
    public static TimeSpan Patience { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Le nom de la façon de lire l'écran qui a marché.</summary>
    public string? LectureRetenue { get; private set; }

    public bool EnCours => _courant is not null;

    /// <summary>La durée enregistrée jusqu'ici, pauses exclues.</summary>
    public TimeSpan Duree => _finis.Aggregate(TimeSpan.Zero, (t, m) => t + m.Duree) + (_courant?.Temps ?? TimeSpan.Zero);

    /// <summary>Ce que pèsent déjà les morceaux.</summary>
    public long Taille
    {
        get
        {
            long total = 0;
            try
            {
                foreach (var f in Directory.EnumerateFiles(dossierDeTravail, "video-*.mkv")) total += new FileInfo(f).Length;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return total;
        }
    }

    private sealed class Courant
    {
        public required Process Processus;
        public required string Video;
        public readonly List<(IPisteSon Piste, string Fichier)> Pistes = [];
        public TimeSpan Temps;
        public int Images;
        public readonly TaskCompletionSource PremiereImage = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly StringBuilder Fin = new();
        public Task? Lecteur;
    }

    /// <summary>Ouvre un morceau. Revient quand la première image est écrite. Lève une exception si l'écran ne se lit pas.</summary>
    public async Task Commencer()
    {
        if (_courant is not null) return;
        Directory.CreateDirectory(dossierDeTravail);
        var raisons = new List<string>();
        for (; _lecture < lectures.Count; _lecture++)
        {
            var (nom, entree, filtre) = lectures[_lecture];
            var numero = _finis.Count + 1;
            var courant = Ouvrir(entree, filtre, numero);
            var fini = await Task.WhenAny(courant.PremiereImage.Task, courant.Processus.WaitForExitAsync(), Task.Delay(Patience));
            if (courant.PremiereImage.Task.IsCompleted)
            {
                _courant = courant;
                if (LectureRetenue != nom) journal($"Écran lu par {nom}.");
                LectureRetenue = nom;
                return;
            }
            // Pas d'image : on passe à la façon suivante, sans rien garder de cet essai.
            raisons.Add($"{nom} : {(courant.Processus.HasExited ? DerniereLigne(courant) : "aucune image en " + Patience.TotalSeconds + " s")}");
            journal($"{nom} ne donne pas d'image, essai suivant.");
            await Fermer(courant, proprement: false);
            foreach (var (_, fichier) in courant.Pistes) Effacer(fichier);
            Effacer(courant.Video);
        }
        throw new InvalidOperationException("L'écran n'a pas pu être lu. " + string.Join(" · ", raisons));
    }

    private Courant Ouvrir(List<string> entree, string? filtre, int numero)
    {
        var video = Path.Combine(dossierDeTravail, $"video-{numero:000}.mkv");
        var info = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in Commandes.Morceau(entree, filtre, imagesParSeconde, video)) info.ArgumentList.Add(a);

        // Le son d'abord : ffmpeg met un instant à démarrer, l'avance du son est retirée en recollant.
        var pistes = new List<(IPisteSon, string)>();
        for (var i = 0; i < sons.Count; i++)
        {
            var piste = sons[i]();
            var fichier = Path.Combine(dossierDeTravail, $"son-{numero:000}-{i}.wav");
            try
            {
                piste.Commencer(fichier);
                pistes.Add((piste, fichier));
            }
            catch (Exception e)
            {
                journal($"Le {piste.Nom} ne peut pas être enregistré : {e.Message}");
                piste.Dispose();
                Effacer(fichier);
            }
        }

        var processus = Process.Start(info)!;
        var courant = new Courant { Processus = processus, Video = video };
        courant.Pistes.AddRange(pistes);
        courant.Lecteur = Task.Run(() => Lire(courant));
        return courant;
    }

    /// <summary>Lit ce que ffmpeg écrit. Ses lignes d'avancement finissent par un retour chariot, pas par un saut de ligne.</summary>
    private void Lire(Courant c)
    {
        var ligne = new StringBuilder();
        var lecteur = c.Processus.StandardError;
        int car;
        while ((car = lecteur.Read()) >= 0)
        {
            if (car != '\r' && car != '\n') { ligne.Append((char)car); continue; }
            if (ligne.Length == 0) continue;
            var texte = ligne.ToString();
            ligne.Clear();
            if (Commandes.LireImages(texte) is { } images)
            {
                c.Images = images;
                if (Commandes.LireTemps(texte) is { } temps) c.Temps = temps;
                if (images > 0) c.PremiereImage.TrySetResult();
            }
            else
            {
                lock (c.Fin)
                {
                    c.Fin.AppendLine(texte);
                    if (c.Fin.Length > 4000) c.Fin.Remove(0, c.Fin.Length - 4000);
                }
            }
        }
        if (ligne.Length > 0) lock (c.Fin) c.Fin.AppendLine(ligne.ToString());
    }

    private static string DerniereLigne(Courant c)
    {
        lock (c.Fin)
            return c.Fin.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "ffmpeg s'est arrêté";
    }

    /// <summary>Ferme le morceau en cours (pause ou fin) et le garde s'il contient des images.</summary>
    public async Task Pause()
    {
        var c = _courant;
        if (c is null) return;
        _courant = null;
        var durees = await Fermer(c, proprement: true);
        if (c.Temps <= TimeSpan.Zero || !File.Exists(c.Video))
        {
            journal("Morceau vide, laissé de côté.");
            return;
        }
        var pistes = c.Pistes.Select((p, i) => new Commandes.Piste(p.Fichier, Commandes.Decalage(durees[i], c.Temps))).ToList();
        _finis.Add(new Commandes.MorceauFini(c.Video, c.Temps, pistes));
        journal($"Morceau {_finis.Count} : {c.Temps.TotalSeconds:0.0} s" +
                string.Concat(pistes.Select(p => $", son en avance de {p.Decalage.TotalMilliseconds:0} ms")));
    }

    /// <summary>
    /// Arrête ffmpeg et les pistes au même instant. Proprement, c'est un « q » : ffmpeg écrit ses dernières images et
    /// ferme le fichier. Rend la durée de chaque piste.
    /// </summary>
    private static async Task<TimeSpan[]> Fermer(Courant c, bool proprement)
    {
        try
        {
            if (proprement && !c.Processus.HasExited)
            {
                await c.Processus.StandardInput.WriteAsync("q");
                await c.Processus.StandardInput.FlushAsync();
            }
        }
        catch (IOException) { }
        var durees = c.Pistes.Select(p => { try { return p.Piste.Arreter(); } catch (Exception) { return TimeSpan.Zero; } }).ToArray();
        foreach (var (piste, _) in c.Pistes) piste.Dispose();
        try
        {
            if (!proprement) c.Processus.Kill();
            await c.Processus.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (TimeoutException) { try { c.Processus.Kill(); } catch (Exception) { } }
        catch (InvalidOperationException) { }
        if (c.Lecteur is not null) await c.Lecteur;
        c.Processus.Dispose();
        return durees;
    }

    /// <summary>
    /// Ferme le dernier morceau et recolle le tout dans ce fichier (MP4 ou GIF). Le dossier de travail n'est effacé
    /// qu'une fois le fichier fini : en cas d'échec, les morceaux restent.
    /// </summary>
    public async Task<string> Terminer(Format format, string sortie, IProgress<double>? avancement = null)
    {
        await Pause();
        if (_finis.Count == 0) throw new InvalidOperationException("Rien n'a été enregistré.");
        var liste = Path.Combine(dossierDeTravail, "videos.txt");
        await File.WriteAllTextAsync(liste, Commandes.ListeDeConcat(_finis.Select(m => m.Video)));
        var arguments = format == Format.Gif ? Commandes.Gif(liste, sortie) : Commandes.Assembler(liste, _finis, sortie);
        var total = Duree;
        var (code, fin) = await Executer(ffmpeg, arguments, t => avancement?.Report(total > TimeSpan.Zero ? Math.Min(1, t / total) : 0));
        if (code != 0 || !File.Exists(sortie))
        {
            journal(fin);
            Effacer(sortie);
            throw new InvalidOperationException($"Les morceaux n'ont pas pu être recollés. Ils restent dans {dossierDeTravail}.");
        }
        Abandonner();
        return sortie;
    }

    /// <summary>Arrête tout et efface le dossier de travail.</summary>
    public void Abandonner()
    {
        if (_courant is { } c)
        {
            _courant = null;
            try { c.Processus.Kill(); } catch (Exception) { }
            foreach (var (piste, _) in c.Pistes) piste.Dispose();
        }
        try { Directory.Delete(dossierDeTravail, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Lance ffmpeg jusqu'au bout. Rend son code de sortie et ses dernières lignes.</summary>
    public static async Task<(int Code, string Fin)> Executer(string ffmpeg, IEnumerable<string> arguments, Action<TimeSpan>? temps = null)
    {
        var info = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        using var p = Process.Start(info)!;
        var fin = new StringBuilder();
        var ligne = new StringBuilder();
        await Task.Run(() =>
        {
            int car;
            while ((car = p.StandardError.Read()) >= 0)
            {
                if (car != '\r' && car != '\n') { ligne.Append((char)car); continue; }
                if (ligne.Length == 0) continue;
                var texte = ligne.ToString();
                ligne.Clear();
                if (Commandes.LireTemps(texte) is { } t)
                {
                    temps?.Invoke(t);
                    continue;
                }
                fin.AppendLine(texte);
                if (fin.Length > 4000) fin.Remove(0, fin.Length - 4000);
            }
        });
        await p.WaitForExitAsync();
        return (p.ExitCode, fin.ToString());
    }

    private static void Effacer(string fichier)
    {
        try { File.Delete(fichier); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

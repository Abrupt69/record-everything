using System.IO;
using System.Reflection;

namespace RecordEverything;

/// <summary>
/// Où trouver ffmpeg. Dans l'ordre : le dossier de cette application dans le profil, ceux que les autres outils de la
/// famille ont déjà posés (Download, Compress, Convert Everything), puis le PATH. S'il manque, celui que l'exécutable
/// transporte est déposé dans le profil, une fois pour toutes.
/// </summary>
internal static class Outils
{
    private const string NomAssemblage = "RecordEverything.Charge";

    private static string Profil => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string Dossier { get; } = Path.Combine(Profil, "Record Everything");

    // Écrit en dernier : sa présence dit que le dépôt est allé au bout.
    private static string Temoin => Path.Combine(Dossier, "outils-complets-1.txt");

    public static string? TrouverFfmpeg()
    {
        var ici = Path.Combine(Dossier, "ffmpeg.exe");
        if (File.Exists(Temoin) && File.Exists(ici)) return ici;
        foreach (var voisin in new[] { "Download Everything", "Compress Everything", "Convert Everything" })
        {
            var chemin = Path.Combine(Profil, voisin, "ffmpeg.exe");
            if (File.Exists(chemin)) return chemin;
        }
        foreach (var dossier in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidat = Path.Combine(dossier.Trim('"'), "ffmpeg.exe");
                if (File.Exists(candidat)) return candidat;
            }
            catch (ArgumentException)
            {
                // Une entrée du PATH mal écrite ne doit pas empêcher de lire les suivantes.
            }
        }
        return null;
    }

    /// <summary>Dépose dans le profil le ffmpeg embarqué. Rend faux si l'exécutable n'en transporte pas.</summary>
    public static bool Deployer()
    {
        Assembly charge;
        try
        {
            charge = Assembly.Load(new AssemblyName(NomAssemblage));
        }
        catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            return false;
        }

        // Les bibliothèques d'abord, le programme ensuite : il n'apparaît qu'une fois ce dont il dépend en place.
        var noms = charge.GetManifestResourceNames()
            .OrderBy(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (noms.Length == 0) return false;

        try
        {
            Directory.CreateDirectory(Dossier);
            foreach (var nom in noms)
            {
                var cible = Path.Combine(Dossier, Path.GetFileName(nom));
                if (File.Exists(cible)) continue;
                var provisoire = cible + ".partiel";
                using (var source = charge.GetManifestResourceStream(nom)!)
                using (var sortie = new FileStream(provisoire, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                    source.CopyTo(sortie);
                File.Move(provisoire, cible, overwrite: true);
            }
            File.WriteAllText(Temoin, $"Outils déposés le {DateTime.Now:dd/MM/yyyy} par Record Everything.");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

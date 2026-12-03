using System.Globalization;
using System.IO;

namespace RecordEverything;

/// <summary>Les choix de la fenêtre, gardés d'une fois sur l'autre dans un petit fichier « clé=valeur » du profil.</summary>
public sealed class Reglages(string fichier)
{
    private readonly Dictionary<string, string> _valeurs = Lire(fichier);

    private static Dictionary<string, string> Lire(string fichier)
    {
        var valeurs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var ligne in File.ReadAllLines(fichier))
            {
                var i = ligne.IndexOf('=');
                if (i > 0) valeurs[ligne[..i].Trim()] = ligne[(i + 1)..].Trim();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return valeurs;
    }

    public string Texte(string cle, string defaut) => _valeurs.TryGetValue(cle, out var v) && v.Length > 0 ? v : defaut;

    public Zone? Zone(string cle)
    {
        var morceaux = Texte(cle, "").Split(',');
        if (morceaux.Length != 4) return null;
        var n = new int[4];
        for (var i = 0; i < 4; i++)
            if (!int.TryParse(morceaux[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i])) return null;
        var z = new Zone(n[0], n[1], n[2], n[3]);
        return z.EstVide ? null : z;
    }

    public void Mettre(string cle, string valeur) => _valeurs[cle] = valeur;

    public void Mettre(string cle, Zone? zone) =>
        _valeurs[cle] = zone is { } z ? string.Create(CultureInfo.InvariantCulture, $"{z.X},{z.Y},{z.Largeur},{z.Hauteur}") : "";

    public void Enregistrer()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fichier)!);
            File.WriteAllLines(fichier, _valeurs.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

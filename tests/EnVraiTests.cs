using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using NAudio.Wave;
using RecordEverything;
using Xunit;

namespace RecordEverything.Tests;

/// <summary>
/// De vrais enregistrements avec le ffmpeg du poste. L'écran est remplacé par la mire de ffmpeg (testsrc, lue en temps
/// réel) pour que les tests ne dépendent pas de ce qui est affiché, et le son par une piste qui écrit un « la » à la
/// bonne durée.
/// </summary>
public class EnVraiTests
{
    private static readonly string Ffmpeg = Outils.TrouverFfmpeg() ?? throw new InvalidOperationException("ffmpeg introuvable");

    private static (string, List<string>, string?) Mire() =>
        ("la mire", ["-re", "-f", "lavfi", "-i", "testsrc=size=320x240:rate=30"], null);

    private static (string, List<string>, string?) EcranQuiNExistePas() =>
        ("une fenêtre absente", ["-f", "gdigrab", "-i", "title=Fenêtre qui n'existe pas 7f3a"], null);

    /// <summary>Une piste de son de test : un « la » de la durée écoulée entre Commencer et Arreter.</summary>
    private sealed class PisteDeTest : IPisteSon
    {
        private string? _fichier;
        private readonly Stopwatch _chrono = new();
        public string Nom => "son de test";
        public void Commencer(string fichier) { _fichier = fichier; _chrono.Restart(); }
        public TimeSpan Arreter()
        {
            var duree = _chrono.Elapsed;
            var format = new WaveFormat(48000, 16, 2);
            using var w = new WaveFileWriter(_fichier!, format);
            var n = (int)(duree.TotalSeconds * 48000);
            var echantillon = new byte[4];
            for (var i = 0; i < n; i++)
            {
                var v = (short)(Math.Sin(2 * Math.PI * 440 * i / 48000.0) * 8000);
                BitConverter.TryWriteBytes(echantillon, v);
                BitConverter.TryWriteBytes(echantillon.AsSpan(2), v);
                w.Write(echantillon, 0, 4);
            }
            return duree;
        }
        public void Dispose() { }
    }

    /// <summary>Durée et flux d'un fichier, lus dans ce que ffmpeg en dit.</summary>
    private static async Task<(TimeSpan Duree, bool Video, bool Son)> Examiner(string fichier)
    {
        var (_, fin) = await Enregistreur.Executer(Ffmpeg, ["-hide_banner", "-i", fichier]);
        var d = Regex.Match(fin, @"Duration: (\d+):(\d+):(\d+\.\d+)");
        var duree = d.Success
            ? new TimeSpan(0, int.Parse(d.Groups[1].Value), int.Parse(d.Groups[2].Value)) + TimeSpan.FromSeconds(double.Parse(d.Groups[3].Value, CultureInfo.InvariantCulture))
            : TimeSpan.Zero;
        return (duree, fin.Contains("Video:"), fin.Contains("Audio:"));
    }

    [Fact]
    public async Task Un_enregistrement_avec_une_pause_donne_un_seul_mp4_avec_le_son()
    {
        var racine = Directory.CreateTempSubdirectory("record-essai-").FullName;
        var travail = Path.Combine(racine, "en-cours");
        var journal = new List<string>();
        var e = new Enregistreur(Ffmpeg, [EcranQuiNExistePas(), Mire()], 30, [() => new PisteDeTest()], travail, journal.Add);

        await e.Commencer();
        Assert.Equal("la mire", e.LectureRetenue);   // la première façon n'a rien donné, la seconde a été gardée
        await Task.Delay(2000);
        await e.Pause();
        await Task.Delay(1000);                      // la pause ne compte pas
        await e.Commencer();
        await Task.Delay(1500);
        await e.Pause();
        var attendu = e.Duree;                       // ce que les deux morceaux ont filmé, pause exclue
        var sortie = Path.Combine(racine, "sortie.mp4");
        var avancement = new List<double>();
        await e.Terminer(Format.Mp4, sortie, new Progress<double>(avancement.Add));

        var (duree, video, son) = await Examiner(sortie);
        Assert.True(video && son, string.Join("\n", journal));
        Assert.InRange(attendu.TotalSeconds, 3.5, 6.0);    // 2 s + 1,5 s, plus le temps que ffmpeg annonce sa première image
        Assert.True(Math.Abs((duree - attendu).TotalSeconds) < 0.15, $"{duree} pour {attendu} filmés\n" + string.Join("\n", journal));
        Assert.False(Directory.Exists(travail));     // les morceaux sont effacés une fois le fichier fini
        Assert.Contains(journal, l => l.StartsWith("Morceau 2"));
        Directory.Delete(racine, true);
    }

    [Fact]
    public async Task Un_gif_anime_sort_sans_son()
    {
        var racine = Directory.CreateTempSubdirectory("record-gif-").FullName;
        var e = new Enregistreur(Ffmpeg, [Mire()], 30, [], Path.Combine(racine, "en-cours"), _ => { });
        await e.Commencer();
        await Task.Delay(1500);
        await e.Pause();
        var attendu = e.Duree;
        var sortie = Path.Combine(racine, "sortie.gif");
        await e.Terminer(Format.Gif, sortie);
        var tete = new byte[6];
        using (var f = File.OpenRead(sortie)) f.ReadExactly(tete);
        Assert.Equal("GIF89a", System.Text.Encoding.ASCII.GetString(tete));
        var (duree, _, son) = await Examiner(sortie);
        Assert.False(son);
        Assert.True(Math.Abs((duree - attendu).TotalSeconds) < 0.15, $"{duree} pour {attendu} filmés");
        Directory.Delete(racine, true);
    }

    [Fact]
    public async Task Rien_ne_se_lit_alors_l_enregistrement_le_dit()
    {
        var racine = Directory.CreateTempSubdirectory("record-rien-").FullName;
        var e = new Enregistreur(Ffmpeg, [EcranQuiNExistePas()], 30, [], Path.Combine(racine, "en-cours"), _ => { });
        var erreur = await Assert.ThrowsAsync<InvalidOperationException>(e.Commencer);
        Assert.StartsWith("L'écran n'a pas pu être lu.", erreur.Message);
        e.Abandonner();
        Directory.Delete(racine, true);
    }

    [Fact]
    public async Task Une_image_de_l_ecran_est_un_png()
    {
        var racine = Directory.CreateTempSubdirectory("record-image-").FullName;
        var sortie = Path.Combine(racine, "capture.png");
        var (code, fin) = await Enregistreur.Executer(Ffmpeg, Commandes.Image(new Zone(0, 0, 200, 100), sortie));
        Assert.True(code == 0 && File.Exists(sortie), fin);
        var tete = new byte[4];
        using (var f = File.OpenRead(sortie)) f.ReadExactly(tete);
        Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, tete);
        Directory.Delete(racine, true);
    }

    [Fact]
    public void Le_son_du_pc_est_comble_de_silence_quand_rien_ne_joue()
    {
        if (PisteWasapi.NomDeLaSortie() is null) return;   // pas de sortie son sur ce poste
        var fichier = Path.Combine(Directory.CreateTempSubdirectory("record-son-").FullName, "pc.wav");
        using var piste = new PisteWasapi(sonDuPc: true);
        // Windows met un moment à ouvrir la capture : ce moment compte, le son suit lhorloge depuis Commencer.
        var chrono = Stopwatch.StartNew();
        piste.Commencer(fichier);
        Thread.Sleep(1500);
        var duree = piste.Arreter();
        var ecoule = chrono.Elapsed.TotalSeconds;
        Assert.InRange(duree.TotalSeconds, ecoule - 0.15, ecoule + 0.02);
        using var relu = new WaveFileReader(fichier);
        Assert.Equal(duree.TotalSeconds, relu.TotalTime.TotalSeconds, 2);
        Assert.Equal(48000, relu.WaveFormat.SampleRate);
    }
}

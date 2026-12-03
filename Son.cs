using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace RecordEverything;

/// <summary>Une source de son enregistrée dans un fichier WAV, le temps d'un morceau.</summary>
public interface IPisteSon : IDisposable
{
    string Nom { get; }

    /// <summary>Commence à écrire dans ce fichier. Lève une exception si l'appareil n'est pas disponible.</summary>
    void Commencer(string fichier);

    /// <summary>Arrête et rend la durée écrite.</summary>
    TimeSpan Arreter();
}

/// <summary>
/// Le son du PC (ce que jouent les haut-parleurs, par la boucle de WASAPI) ou le micro, en WAV 48 kHz 16 bits stéréo.
/// Windows ne livre rien tant que le PC est muet : chaque paquet reçu porte l'heure de son premier échantillon, et
/// le trou qui le précède est comblé de silence. Le son reste ainsi calé sur l'horloge, donc sur l'image.
/// </summary>
public sealed class PisteWasapi(bool sonDuPc) : IPisteSon
{
    private static readonly WaveFormat FormatVoulu = new(48000, 16, 2);
    private readonly object _verrou = new();
    private WasapiRecorder? _enregistreur;
    private WaveFileWriter? _ecrivain;
    private long _debut;     // en centaines de nanosecondes, l'horloge des paquets de WASAPI
    private long _ecrits;

    public string Nom => sonDuPc ? "son du PC" : "micro";

    /// <summary>Le nom du micro par défaut, null s'il n'y en a pas.</summary>
    public static string? NomDuMicro() => NomParDefaut(DataFlow.Capture);

    /// <summary>Le nom de la sortie son par défaut, null s'il n'y en a pas.</summary>
    public static string? NomDeLaSortie() => NomParDefaut(DataFlow.Render);

    private static string? NomParDefaut(DataFlow sens)
    {
        try
        {
            using var enumerateur = new MMDeviceEnumerator();
            if (!enumerateur.HasDefaultAudioEndpoint(sens, Role.Console)) return null;
            using var appareil = enumerateur.GetDefaultAudioEndpoint(sens, Role.Console);
            return appareil.FriendlyName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static long Maintenant() => (long)(Stopwatch.GetTimestamp() * (10_000_000.0 / Stopwatch.Frequency));

    public void Commencer(string fichier)
    {
        var constructeur = new WasapiRecorderBuilder().WithFormat(FormatVoulu);
        if (sonDuPc) constructeur = constructeur.WithLoopbackCapture();
        _enregistreur = constructeur.Build();
        _ecrivain = new WaveFileWriter(fichier, _enregistreur.WaveFormat);
        _ecrits = 0;
        _enregistreur.DataAvailable += Recevoir;
        _debut = Maintenant();
        _enregistreur.StartRecording();
    }

    private void Recevoir(ReadOnlySpan<byte> paquet, AudioClientBufferFlags drapeaux, long positionAppareil, long heure)
    {
        lock (_verrou)
        {
            if (_ecrivain is null) return;
            if (heure > 0) CombleJusqua(heure);
            if ((drapeaux & AudioClientBufferFlags.Silent) != 0) EcrireDuSilence(paquet.Length);
            else _ecrivain.Write(paquet);
            _ecrits += paquet.Length;
        }
    }

    /// <summary>Remplit de silence jusqu'à cette heure, si le fichier est en retard de plus d'une milliseconde.</summary>
    private void CombleJusqua(long heure)
    {
        var format = _ecrivain!.WaveFormat;
        var attendu = (long)((heure - _debut) / 10_000_000.0 * format.AverageBytesPerSecond);
        attendu -= attendu % format.BlockAlign;
        var manque = attendu - _ecrits;
        if (manque <= format.AverageBytesPerSecond / 1000) return;
        EcrireDuSilence((int)Math.Min(manque, int.MaxValue));
        _ecrits += manque;
    }

    private void EcrireDuSilence(int octets)
    {
        Span<byte> zero = stackalloc byte[4096];
        zero.Clear();
        while (octets > 0)
        {
            var n = Math.Min(octets, zero.Length);
            _ecrivain!.Write(zero[..n]);
            octets -= n;
        }
    }

    public TimeSpan Arreter()
    {
        var fin = Maintenant();
        try { _enregistreur?.StopRecording(); } catch (Exception) { }
        lock (_verrou)
        {
            if (_ecrivain is null) return TimeSpan.Zero;
            CombleJusqua(fin);
            var duree = TimeSpan.FromSeconds((double)_ecrits / _ecrivain.WaveFormat.AverageBytesPerSecond);
            _ecrivain.Dispose();
            _ecrivain = null;
            return duree;
        }
    }

    public void Dispose()
    {
        lock (_verrou)
        {
            _ecrivain?.Dispose();
            _ecrivain = null;
        }
        _enregistreur?.Dispose();
        _enregistreur = null;
    }
}

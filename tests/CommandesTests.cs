using RecordEverything;
using Xunit;

namespace RecordEverything.Tests;

public class CommandesTests
{
    [Fact]
    public void Une_zone_impaire_est_ramenee_a_des_dimensions_paires()
    {
        Assert.Equal(new Zone(10, 20, 800, 600), new Zone(10, 20, 801, 601).Paire());
        Assert.Equal(new Zone(-1920, 0, 1920, 1080), new Zone(-1920, 0, 1920, 1080).Paire());
    }

    [Fact]
    public void L_intersection_de_deux_zones()
    {
        var ecran = new Zone(0, 0, 1920, 1080);
        Assert.Equal(new Zone(1800, 1000, 120, 80), ecran.Inter(new Zone(1800, 1000, 500, 500)));
        Assert.True(ecran.Inter(new Zone(2000, 0, 10, 10)).EstVide);
        Assert.True(ecran.Contient(new Zone(0, 0, 1920, 1080)));
        Assert.False(ecran.Contient(new Zone(1, 0, 1920, 1080)));
    }

    [Fact]
    public void La_duplication_lit_la_zone_relative_a_son_ecran_et_rapatrie_les_images()
    {
        var lecture = new Lecture(Moteur.Duplication, new Zone(2020, 110, 641, 481), 1, new Zone(100, 110, 641, 481));
        var (entree, filtre) = Commandes.Entree(lecture, 60);
        Assert.Equal(["-f", "lavfi", "-i"], entree.Take(3));
        Assert.Equal("ddagrab=output_idx=1:framerate=60:draw_mouse=1:offset_x=100:offset_y=110:video_size=640x480", entree[3]);
        Assert.Equal("hwdownload,format=bgra", filtre);
    }

    [Fact]
    public void Gdi_lit_la_zone_en_coordonnees_du_bureau_meme_negatives()
    {
        var (entree, filtre) = Commandes.Entree(new Lecture(Moteur.Gdi, new Zone(-1280, -200, 1280, 1024)), 30);
        Assert.Null(filtre);
        Assert.Equal(["-f", "gdigrab", "-framerate", "30", "-draw_mouse", "1", "-offset_x", "-1280", "-offset_y", "-200",
                      "-video_size", "1280x1024", "-i", "desktop"], entree);
    }

    [Fact]
    public void Un_morceau_ecoute_son_entree_pour_s_arreter_et_n_a_pas_de_son()
    {
        var a = Commandes.Morceau(["-f", "gdigrab", "-i", "desktop"], "hwdownload,format=bgra", 30, "video-001.mkv");
        Assert.DoesNotContain("-nostdin", a);
        Assert.Equal("video-001.mkv", a[^1]);
        Assert.Contains("-an", a);
        Assert.Equal("hwdownload,format=bgra", a[a.IndexOf("-vf") + 1]);
        Assert.Equal("60", a[a.IndexOf("-g") + 1]);
        Assert.Equal("yuv420p", a[a.IndexOf("-pix_fmt") + 1]);
    }

    [Fact]
    public void Une_image_est_une_seule_trame_en_png()
    {
        var a = Commandes.Image(new Zone(0, 0, 101, 51), "capture.png");
        Assert.Equal("1", a[a.IndexOf("-frames:v") + 1]);
        Assert.Equal("100x50", a[a.IndexOf("-video_size") + 1]);
        Assert.Equal("capture.png", a[^1]);
    }

    [Fact]
    public void La_liste_de_concat_echappe_les_apostrophes_et_les_barres()
    {
        var texte = Commandes.ListeDeConcat([@"C:\a\l'été\video-001.mkv"]);
        Assert.Equal("ffconcat version 1.0\nfile 'C:/a/l'\\''été/video-001.mkv'\n", texte);
    }

    [Fact]
    public void Le_decalage_est_l_avance_du_son_sur_l_image()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(400), Commandes.Decalage(TimeSpan.FromSeconds(5.4), TimeSpan.FromSeconds(5)));
        Assert.Equal(TimeSpan.Zero, Commandes.Decalage(TimeSpan.FromSeconds(4.9), TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Sans_son_les_morceaux_sont_recolles_sans_reencoder()
    {
        var a = Commandes.Assembler("liste.txt", [new Commandes.MorceauFini("v1.mkv", TimeSpan.FromSeconds(3), [])], "sortie.mp4");
        Assert.Equal("copy", a[a.IndexOf("-c") + 1]);
        Assert.DoesNotContain("-filter_complex", a);
        Assert.Equal("sortie.mp4", a[^1]);
    }

    [Fact]
    public void Avec_le_pc_et_le_micro_chaque_morceau_est_recale_melange_puis_mis_bout_a_bout()
    {
        var morceaux = new List<Commandes.MorceauFini>
        {
            new("v1.mkv", TimeSpan.FromSeconds(2), [new("pc1.wav", TimeSpan.FromMilliseconds(350)), new("mic1.wav", TimeSpan.FromMilliseconds(360))]),
            new("v2.mkv", TimeSpan.FromSeconds(1.5), [new("pc2.wav", TimeSpan.FromMilliseconds(300))]),
            new("v3.mkv", TimeSpan.FromSeconds(1), []),
        };
        var a = Commandes.Assembler("liste.txt", morceaux, "sortie.mp4");
        Assert.Equal(["pc1.wav", "mic1.wav", "pc2.wav"], a.Where((_, i) => i > 0 && a[i - 1] == "-i").Skip(1));
        var graphe = a[a.IndexOf("-filter_complex") + 1];
        Assert.Contains("[1:a]atrim=start=0.350,asetpts=PTS-STARTPTS,aresample=48000,apad,atrim=end=2.000[s0_0]", graphe);
        Assert.Contains("[2:a]atrim=start=0.360", graphe);
        Assert.Contains("[s0_0][s0_1]amix=inputs=2:normalize=0:duration=longest[m0]", graphe);
        Assert.Contains("[s1_0]anull[m1]", graphe);
        Assert.Contains("anullsrc=r=48000:cl=stereo,atrim=end=1.000[m2]", graphe);
        Assert.EndsWith("[m0][m1][m2]concat=n=3:v=0:a=1[son]", graphe);
        Assert.Equal("copy", a[a.IndexOf("-c:v") + 1]);
        Assert.Equal("aac", a[a.IndexOf("-c:a") + 1]);
    }

    [Fact]
    public void Ffmpeg_dit_ou_il_en_est()
    {
        const string ligne = "frame=  123 fps= 30 q=-1.0 size=    1024KiB time=00:01:04.10 bitrate=1000kbits/s speed=1x";
        Assert.Equal(123, Commandes.LireImages(ligne));
        Assert.Equal(TimeSpan.FromSeconds(64.1), Commandes.LireTemps(ligne));
        Assert.Null(Commandes.LireTemps("Input #0, gdigrab, from 'desktop':"));
        Assert.Null(Commandes.LireTemps("time=N/A bitrate=N/A"));
        Assert.Null(Commandes.LireImages("Stream #0:0: Video: bmp"));
    }

    [Fact]
    public void Un_nom_deja_pris_est_numerote()
    {
        var dossier = Directory.CreateTempSubdirectory("record-noms-").FullName;
        try
        {
            var quand = new DateTime(2026, 12, 3, 10, 15, 42);
            var premier = Commandes.NomLibre(dossier, "Enregistrement", quand, ".mp4");
            Assert.Equal("Enregistrement du 03-12-2026 à 10h15.mp4", Path.GetFileName(premier));
            File.WriteAllText(premier, "");
            Assert.Equal("Enregistrement du 03-12-2026 à 10h15 (2).mp4", Path.GetFileName(Commandes.NomLibre(dossier, "Enregistrement", quand, ".mp4")));
            Assert.Equal("Capture du 03-12-2026 à 10h15m42.png", Path.GetFileName(Commandes.NomLibre(dossier, "Capture", quand, ".png", true)));
        }
        finally { Directory.Delete(dossier, true); }
    }

    [Fact]
    public void Le_chrono_et_les_tailles_se_lisent()
    {
        Assert.Equal("00:07", Commandes.Chrono(TimeSpan.FromSeconds(7.9)));
        Assert.Equal("04:07", Commandes.Chrono(TimeSpan.FromSeconds(247)));
        Assert.Equal("1:02:03", Commandes.Chrono(new TimeSpan(1, 2, 3)));
        Assert.Equal("512 Ko", Commandes.Lisible(512 * 1024));
        Assert.Equal("2,5 Mo", Commandes.Lisible(2_621_440));
        Assert.Equal("156 Mo", Commandes.Lisible(156L * 1024 * 1024));
    }

    [Fact]
    public void Une_zone_dans_un_ecran_lisible_passe_d_abord_par_la_duplication()
    {
        var ecrans = new[]
        {
            new Ecran("Écran 1", new Zone(0, 0, 1920, 1080), true, 0),
            new Ecran("Écran 2", new Zone(1920, 0, 2560, 1440), false, 1),
            new Ecran("Écran 3", new Zone(-1280, 0, 1280, 1024), false, null),
        };
        var dansLe2 = Ecrans.FaconsDeLire(new Zone(2020, 100, 800, 600), ecrans);
        Assert.Equal([Moteur.Duplication, Moteur.Gdi], dansLe2.Select(l => l.Moteur));
        Assert.Equal(1, dansLe2[0].Sortie);
        Assert.Equal(new Zone(100, 100, 800, 600), dansLe2[0].ZoneDansLaSortie);

        // À cheval sur deux écrans, ou sur un écran de l'autre carte graphique : GDI seulement.
        Assert.Equal([Moteur.Gdi], Ecrans.FaconsDeLire(new Zone(1800, 100, 400, 300), ecrans).Select(l => l.Moteur));
        Assert.Equal([Moteur.Gdi], Ecrans.FaconsDeLire(new Zone(-1000, 100, 400, 300), ecrans).Select(l => l.Moteur));
    }

    [Fact]
    public void Les_ecrans_de_ce_pc_sont_listes()
    {
        var ecrans = Ecrans.Lister();
        Assert.NotEmpty(ecrans);
        Assert.True(ecrans[0].Principal);
        Assert.All(ecrans, e => Assert.False(e.Zone.EstVide));
    }

    [Fact]
    public void Les_reglages_se_retrouvent_d_une_fois_sur_l_autre()
    {
        var fichier = Path.Combine(Directory.CreateTempSubdirectory("record-reglages-").FullName, "reglages.txt");
        var r = new Reglages(fichier);
        r.Mettre("son", "les-deux");
        r.Mettre("zone", new Zone(-10, 20, 640, 480));
        r.Enregistrer();
        var relu = new Reglages(fichier);
        Assert.Equal("les-deux", relu.Texte("son", "pc"));
        Assert.Equal(new Zone(-10, 20, 640, 480), relu.Zone("zone"));
        Assert.Equal("30", relu.Texte("images", "30"));
        Assert.Null(relu.Zone("inconnue"));
        Directory.Delete(Path.GetDirectoryName(fichier)!, true);
    }
}

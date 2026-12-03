# Record Everything

Le magnétoscope de la famille Everything : **on filme l'écran, une fenêtre ou une zone, avec le son du PC et le micro,
et on met en pause quand on veut.** Le tout ressort en un seul MP4, ou en GIF animé.
Un seul `.exe` (Windows 10 et 11), sans installation : .NET et ffmpeg voyagent dedans.
© Dorian BOYER. Créé le 03/12/2026 dans l'atelier d'applis.

![La fenêtre](captures/fenetre.png)

## S'en servir

**Télécharger l'exe** : page [Releases](https://github.com/Abrupt69/record-everything/releases/latest), fichier
`RecordEverything.exe`. On le lance, c'est tout (rien à installer, rien à compiler).

1. **Source** : un **écran** entier (au choix s'il y en a plusieurs), une **fenêtre** ouverte, ou une **zone** tracée à la
   souris sur un voile qui couvre le bureau (Échap pour annuler).
2. **Son** : aucun, le son du **PC** (ce que jouent les haut-parleurs ou le casque), le **micro**, ou **PC + micro**
   mélangés, pour commenter ce qu'on montre.
3. **Format** : **MP4** (se lit partout) ou **GIF** animé (muet, 960 px de large au plus, pour un message ou un tuto),
   à 30 ou 60 images par seconde.
4. **Enregistrer.** Après trois secondes (ou tout de suite, au choix), la fenêtre se range dans la barre des tâches.
   Le voyant rouge et le chrono disent que ça tourne.
5. **Pause** et **Reprendre** autant de fois qu'on veut : tout finit dans le même fichier. **Arrêter** assemble le
   fichier, rangé par défaut dans `Vidéos\Record Everything`, sous le nom « Enregistrement du 03-12-2026 à 10h15.mp4 ».

Sans revenir à la fenêtre :

| Raccourci (partout dans Windows) | Effet |
|---|---|
| `Ctrl+Alt+R` | Enregistrer, ou arrêter |
| `Ctrl+Alt+P` | Pause, ou reprendre |
| `Ctrl+Alt+I` | Une image de la source en PNG, même en plein enregistrement |

La vignette de l'appli dans la barre des tâches porte aussi les boutons Pause et Arrêter, et l'icône y passe au rouge
pendant l'enregistrement, au jaune en pause. **Abandonner** jette l'enregistrement (deux clics, pour ne pas le faire
par mégarde). Fermer la fenêtre en plein enregistrement ne perd rien : le fichier est assemblé d'abord.

Les vidéos sortent légères pour un écran (une diapositive qui ne bouge pas ne pèse presque rien), mais pas au plus serré :
pour les envoyer, [Compress Everything](https://github.com/Abrupt69/compress-everything) les allège encore.

## Pour le développeur

```powershell
dotnet test tests                       # 21 tests, dont 5 de vrais enregistrements avec le ffmpeg du poste
..\..\outils\construire.ps1 . -Nom RecordEverything -Version 1.0.0   # l'exe dans ..\..\sorties\RecordEverything\app
pwsh -File creer-icone.ps1 [-Apercu apercu.png]                     # redessine icone.ico (pause blanche, lecture ambre)
```

| Fichier | Rôle |
|---|---|
| `Commandes.cs` | Les lignes de commande de ffmpeg (lecture de l'écran, morceaux, assemblage, GIF, image) et la lecture de ce qu'il répond. Rien n'y touche l'écran : d'où les tests. |
| `Enregistreur.cs` | Un enregistrement : morceaux, pause, essai des façons de lire l'écran, assemblage final. |
| `Son.cs` | Le son du PC (boucle WASAPI) et le micro, par NAudio, en WAV calé sur l'horloge. |
| `Ecrans.cs` | Écrans, fenêtres, souris, en pixels réels ; et quels écrans la duplication du bureau sait lire (DXGI). |
| `ChoixDeZone.cs` | Le voile où l'on trace la zone. |
| `Outils.cs` + `Charge\` | ffmpeg, pris chez Download, Compress ou Convert Everything, sinon déposé au premier lancement depuis l'exe. |

### Comment ça marche, et pourquoi (décisions du 03/12/2026)

- **Lire l'écran : la duplication du bureau d'abord, GDI ensuite.** La duplication de Windows (`ddagrab` de ffmpeg) fait
  travailler la carte graphique et tient 60 images par seconde. Elle ne lit que les écrans de la carte graphique
  principale, et rien quand l'écran est en veille : si elle ne donne pas d'image en 5 s, l'appli passe à la copie
  d'écran GDI (`gdigrab`), plus lente mais qui marche partout. Sur le portable de Dorian, écran en veille, GDI tient
  environ 4 images par seconde : la mesure de vitesse réelle reste à faire écran allumé.
- **La pause, en morceaux.** ffmpeg ne sait pas faire de pause. Chaque pause ferme un morceau MKV (lisible même si tout
  s'arrête net), la reprise en ouvre un autre, et l'arrêt les recolle sans réencoder l'image (démultiplexeur concat).
- **Le son à part, recalé.** ffmpeg ne sait pas lire le son du PC sous Windows. NAudio l'enregistre dans un WAV par
  morceau. Windows ne livre rien tant que le PC est muet : chaque paquet porte l'heure de son premier échantillon, et
  le trou qui le précède est comblé de silence. Le son démarre un peu avant ffmpeg ; comme les deux s'arrêtent au même
  instant, l'écart des durées donne l'avance à couper (de l'ordre de 150 ms). Le PC et le micro sont mélangés à ce
  moment-là (`amix`), chaque morceau ajusté à la durée exacte de son image.
- **Encodage pendant l'enregistrement en x264 `ultrafast` + `zerolatency`.** Rapide, pour ne pas perdre d'images, et
  sans réserve d'images : sans `zerolatency`, sur un écran lent, la première image mettait plusieurs secondes à sortir
  et l'appli croyait l'écran illisible.
- **Pixels réels.** L'appli est consciente de l'échelle de chaque écran (`PerMonitorV2`) : les zones sont lues en pixels
  réels (`GetCursorPos`, `DWMWA_EXTENDED_FRAME_BOUNDS`), ce que ffmpeg attend, même à 125 ou 150 %.
- **Une fenêtre** est filmée à la place qu'elle occupe au départ (elle passe devant). La déplacer ensuite ne déplace pas
  l'image : c'est le prix d'une capture qui marche avec toutes les fenêtres, y compris celles dessinées par la carte
  graphique (navigateurs, jeux), que `gdigrab` par titre filme en noir.
- **Le logo**, choisi par Dorian : la pause et la lecture côte à côte, les deux barres blanches, le triangle ambre.

## Licence

Le code de Record Everything est sous **licence MIT** (voir `LICENSE`), libre et open source.

## Licences des outils embarqués

ffmpeg (LGPL/GPL selon la compilation, celle de Download Everything) et NAudio (MIT). Le texte de licence de ffmpeg
voyage dans l'exe ; ffmpeg n'est pas dans ce dépôt, il est pris sur le poste au moment de compiler.

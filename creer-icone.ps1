# Dessine l'icône de Record Everything et l'écrit dans icone.ico, en plusieurs tailles.
# Même famille que Download, Compress, Convert et Clean Everything : carré graphite, filet d'un pixel, signe blanc à
# angles vifs, un seul ambre. Le signe, choisi par Dorian le 03/12/2026 : pause et lecture côte à côte, les deux
# barres blanches et le triangle ambre. L'ambre est le triangle, l'action que l'appli lance.
# À relancer seulement si on veut changer le dessin.  pwsh -File creer-icone.ps1 [-Apercu fichier.png]
param([string]$Apercu)
Add-Type -AssemblyName System.Drawing

$graphite = [System.Drawing.Color]::FromArgb(255, 20, 20, 20)
$ambre = [System.Drawing.Color]::FromArgb(255, 255, 176, 0)

# Le dessin en 16 pixels, posé pixel par pixel (sans lissage, un trait réduit bave à cette taille).
function New-ImagePng16 {
    $image = [System.Drawing.Bitmap]::new(16, 16)
    $g = [System.Drawing.Graphics]::FromImage($image)
    $g.SmoothingMode = 'None'
    $g.Clear($graphite)
    $blanc = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::White)
    $g.FillRectangle($blanc, 2, 4, 2, 8)
    $g.FillRectangle($blanc, 5, 4, 2, 8)
    $or = [System.Drawing.SolidBrush]::new($ambre)
    # Triangle en escalier : largeur 1, 2, 3, 4, 4, 3, 2, 1 sur huit rangées.
    $largeurs = 1, 2, 3, 4, 4, 3, 2, 1
    for ($i = 0; $i -lt 8; $i++) { $g.FillRectangle($or, 9, 4 + $i, $largeurs[$i] + 1, 1) }
    $g.Dispose()
    $flux = [System.IO.MemoryStream]::new()
    $image.Save($flux, [System.Drawing.Imaging.ImageFormat]::Png)
    $image.Dispose()
    return , $flux.ToArray()
}

function New-ImagePng([int]$taille) {
    if ($taille -eq 16) { return , (New-ImagePng16) }
    $image = [System.Drawing.Bitmap]::new($taille, $taille)
    $g = [System.Drawing.Graphics]::FromImage($image)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $u = $taille / 64.0   # grille de 64, en multiples de 4 pour tomber sur des pixels entiers

    # Fond graphite aux angles presque nets, et le filet des fenêtres
    $rayon = 3 * $u
    $bord = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $c = $taille - 2 * $rayon
    $bord.AddArc(0, 0, 2 * $rayon, 2 * $rayon, 180, 90)
    $bord.AddArc($c, 0, 2 * $rayon, 2 * $rayon, 270, 90)
    $bord.AddArc($c, $c, 2 * $rayon, 2 * $rayon, 0, 90)
    $bord.AddArc(0, $c, 2 * $rayon, 2 * $rayon, 90, 90)
    $bord.CloseFigure()
    $g.FillPath([System.Drawing.SolidBrush]::new($graphite), $bord)
    $g.DrawPath([System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(255, 58, 58, 58), 1), $bord)

    $blanc = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::White)
    function Rect($x, $y, $l, $h) { $g.FillRectangle($blanc, [single]($x * $u), [single]($y * $u), [single]($l * $u), [single]($h * $u)) }
    Rect 8 16 8 32      # première barre de la pause
    Rect 20 16 8 32     # seconde barre
    # Le triangle de lecture, en ambre.
    $p = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new(34 * $u, 16 * $u),
        [System.Drawing.PointF]::new(58 * $u, 32 * $u),
        [System.Drawing.PointF]::new(34 * $u, 48 * $u))
    $g.FillPolygon([System.Drawing.SolidBrush]::new($ambre), $p)

    $g.Dispose()
    $flux = [System.IO.MemoryStream]::new()
    $image.Save($flux, [System.Drawing.Imaging.ImageFormat]::Png)
    $image.Dispose()
    return , $flux.ToArray()
}

if ($Apercu) {
    $planche = [System.Drawing.Bitmap]::new(520, 280)
    $g = [System.Drawing.Graphics]::FromImage($planche)
    $g.Clear([System.Drawing.Color]::FromArgb(255, 60, 60, 60))
    $x = 12
    foreach ($t in 256, 64, 48, 32, 24, 16) {
        $img = [System.Drawing.Image]::FromStream([System.IO.MemoryStream]::new((New-ImagePng $t)))
        $g.DrawImage($img, $x, 12, $t, $t); $x += $t + 12; $img.Dispose()
    }
    $g.Dispose(); $planche.Save($Apercu, [System.Drawing.Imaging.ImageFormat]::Png); $planche.Dispose()
    "Aperçu écrit : $Apercu"
    return
}

$tailles = 16, 24, 32, 48, 64, 256
$images = foreach ($t in $tailles) { , (New-ImagePng $t) }
$sortie = [System.IO.MemoryStream]::new()
$w = [System.IO.BinaryWriter]::new($sortie)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$tailles.Count)
$position = 6 + 16 * $tailles.Count
for ($i = 0; $i -lt $tailles.Count; $i++) {
    $octet = if ($tailles[$i] -ge 256) { 0 } else { $tailles[$i] }
    $w.Write([byte]$octet); $w.Write([byte]$octet); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$position)
    $position += $images[$i].Length
}
foreach ($image in $images) { $w.Write($image) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'icone.ico'), $sortie.ToArray())
"icone.ico écrit, $($sortie.Length) octets"

# Draws the MaxaScan icon (the logo of the approved vision: blue tile with three dark blocks, like the tiles view)
# into installer\maxascan.ico with 16..256 px images.
# Run: powershell -ExecutionPolicy Bypass -File installer\make-icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class MaxaIcon
{
    static readonly Color Blue = Color.FromArgb(0x4C, 0x8D, 0xFF);
    static readonly Color Dark = Color.FromArgb(0x0E, 0x10, 0x14);

    public static byte[] Png(int size)
    {
        using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            float k = size / 100f;
            g.ScaleTransform(k, k);
            using (var tile = RoundRect(4, 4, 92, 92, 22))
            using (var b = new SolidBrush(Blue)) g.FillPath(b, tile);
            using (var d = new SolidBrush(Dark))
            {
                using (var a = RoundRect(18, 18, 30, 64, 5)) g.FillPath(d, a);
                using (var a = RoundRect(54, 18, 28, 28, 5)) g.FillPath(d, a);
                using (var a = RoundRect(54, 54, 28, 28, 5)) g.FillPath(d, a);
            }
            using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); return ms.ToArray(); }
        }
    }

    static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        float d = r * 2;
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void Ico(string path, int[] sizes)
    {
        var images = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++) images[i] = Png(sizes[i]);
        using (var f = new FileStream(path, FileMode.Create))
        using (var w = new BinaryWriter(f))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                int s = sizes[i];
                w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
                w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                w.Write(images[i].Length); w.Write(offset);
                offset += images[i].Length;
            }
            foreach (var img in images) w.Write(img);
        }
    }
}
'@
$dir = $PSScriptRoot
[MaxaIcon]::Ico((Join-Path $dir 'maxascan.ico'), @(16, 20, 24, 32, 40, 48, 64, 128, 256))
[IO.File]::WriteAllBytes((Join-Path $dir 'maxascan-256.png'), [MaxaIcon]::Png(256))
Write-Host 'maxascan.ico done'

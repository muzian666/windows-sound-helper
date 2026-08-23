# Generates assets/app.ico and assets/app-mirror.ico (speaker glyph; mirror variant
# adds sound waves + accent dot). ICO entries embed PNG directly (Vista+).
# The heavy lifting is done by an inline C# class (C#5-compatible syntax for
# Windows PowerShell 5.1's Add-Type compiler).
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @"
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;

public static class IconBuilder
{
    public static void Write(string path, bool mirror)
    {
        int[] sizes = { 16, 20, 24, 32, 48, 256 };
        byte[][] pngs = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++) pngs[i] = MakePng(sizes[i], mirror);

        MemoryStream ms = new MemoryStream();
        BinaryWriter bw = new BinaryWriter(ms);
        bw.Write((ushort)0); bw.Write((ushort)1); bw.Write((ushort)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            int dim = sizes[i] >= 256 ? 0 : sizes[i];
            bw.Write((byte)dim); bw.Write((byte)dim);
            bw.Write((byte)0); bw.Write((byte)0);
            bw.Write((ushort)1); bw.Write((ushort)32);
            bw.Write((uint)pngs[i].Length);
            bw.Write((uint)offset);
            offset += pngs[i].Length;
        }
        foreach (byte[] p in pngs) bw.Write(p);
        bw.Flush();
        File.WriteAllBytes(path, ms.ToArray());
        bw.Dispose(); ms.Dispose();
    }

    static byte[] MakePng(int size, bool mirror)
    {
        Bitmap bmp = new Bitmap(size, size);
        Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        float s = size / 32f;

        LinearGradientBrush bgBrush = new LinearGradientBrush(
            new Rectangle(0, 0, size, size),
            Color.FromArgb(255, 30, 34, 42), Color.FromArgb(255, 16, 18, 23), 90f);
        GraphicsPath path = new GraphicsPath();
        float r = 7f * s;
        path.AddArc(0, 0, 2*r, 2*r, 180, 90);
        path.AddArc(size - 2*r, 0, 2*r, 2*r, 270, 90);
        path.AddArc(size - 2*r, size - 2*r, 2*r, 2*r, 0, 90);
        path.AddArc(0, size - 2*r, 2*r, 2*r, 90, 90);
        path.CloseFigure();
        g.FillPath(bgBrush, path);

        SolidBrush white = new SolidBrush(Color.FromArgb(242, 244, 248));
        g.FillRectangle(white, 6*s, 13*s, 6*s, 6*s);
        GraphicsPath cone = new GraphicsPath();
        cone.AddPolygon(new PointF[]
        {
            new PointF(11*s, 13*s), new PointF(16*s, 7*s),
            new PointF(16*s, 25*s), new PointF(11*s, 19*s),
        });
        g.FillPath(white, cone);

        Color accent = mirror ? Color.FromArgb(76, 194, 255) : Color.FromArgb(154, 163, 178);
        Pen pen = new Pen(accent, 1.8f * s);
        g.DrawArc(pen, 18*s, 11*s, 5*s, 10*s, -60, 120);
        if (mirror)
        {
            g.DrawArc(pen, 22*s, 8*s, 7*s, 16*s, -55, 110);
            SolidBrush dot = new SolidBrush(accent);
            g.FillEllipse(dot, 20*s, 22*s, 4.5f*s, 4.5f*s);
            dot.Dispose();
        }

        MemoryStream ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        byte[] result = ms.ToArray();
        pen.Dispose(); cone.Dispose(); white.Dispose(); path.Dispose(); bgBrush.Dispose();
        g.Dispose(); bmp.Dispose(); ms.Dispose();
        return result;
    }
}
"@ -ReferencedAssemblies System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $root 'assets'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
[IconBuilder]::Write((Join-Path $outDir 'app.ico'), $false)
[IconBuilder]::Write((Join-Path $outDir 'app-mirror.ico'), $true)
Write-Host "wrote app.ico / app-mirror.ico"

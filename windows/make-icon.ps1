# Draws the app icon, the Mac app's orange tile with a download arrow (Scripts/make-icon.swift),
# and writes it to SoundCloudDownloader\AppIcon.ico for the .exe and its window. The .ico is
# checked in, so building doesn't need this script: run it again only after changing the drawing.
#
#   powershell -ExecutionPolicy Bypass -File windows\make-icon.ps1

$ErrorActionPreference = 'Stop'
$output = Join-Path $PSScriptRoot 'SoundCloudDownloader\AppIcon.ico'

# C# 5, because Windows PowerShell 5.1 compiles it with the .NET Framework compiler.
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class AppIconMaker
{
    // Every size Windows asks for at 100-200 % display scaling, in Explorer and on the taskbar.
    static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };

    public static void Write(string path)
    {
        var images = new List<byte[]>();
        foreach (var size in Sizes)
        {
            using (var bitmap = Render(size))
            {
                // PNG keeps the large images small; the small ones, which windows and old readers load, are bitmaps.
                images.Add(size >= 64 ? Png(bitmap) : Dib(bitmap));
            }
        }
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)Sizes.Length);
            var offset = 6 + 16 * Sizes.Length;
            for (var i = 0; i < Sizes.Length; i++)
            {
                writer.Write((byte)(Sizes[i] >= 256 ? 0 : Sizes[i]));
                writer.Write((byte)(Sizes[i] >= 256 ? 0 : Sizes[i]));
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(images[i].Length);
                writer.Write(offset);
                offset += images[i].Length;
            }
            foreach (var image in images)
            {
                writer.Write(image);
            }
        }
    }

    // The Mac drawing (coordinates as fractions of the tile, y flipped to run downwards), with a slimmer margin
    // because Windows icons fill more of their square. Up to 48 px the shapes are snapped to whole pixels and kept
    // at least a pixel apart, so the arrow and the tray stay crisp and separate.
    static Bitmap Render(int size)
    {
        var snap = size <= 48;
        Func<double, float> at = v => (float)(snap ? Math.Round(v) : v);

        var margin = at(size * 0.0625);
        var unit = size - 2 * margin;
        var center = size / 2f;

        var shaftHalf = snap ? Math.Max(1f, (float)Math.Round(unit * 0.07)) : (float)(unit * 0.07);
        var shaftTop = at(margin + unit * 0.22);
        var headBase = at(margin + unit * 0.54);
        var headHalf = at(unit * 0.22);
        var tip = at(margin + unit * 0.78);
        var trayHeight = snap ? Math.Max(1f, (float)Math.Round(unit * 0.06)) : (float)(unit * 0.06);
        var trayTop = Math.Max(at(margin + unit * 0.82), tip + 1);
        var trayLeft = at(margin + unit * 0.2);

        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.FromArgb(0, 0, 0, 0));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            var tile = new RectangleF(margin, margin, unit, unit);
            using (var path = RoundedRectangle(tile, unit * 0.225f))
            using (var gradient = new LinearGradientBrush(
                new RectangleF(tile.X, tile.Y - 1, tile.Width, tile.Height + 2),
                Color.FromArgb(255, 153, 38), Color.FromArgb(255, 85, 0), LinearGradientMode.Vertical))
            {
                g.FillPath(gradient, path);
            }

            using (var white = new SolidBrush(Color.White))
            {
                g.FillRectangle(white, center - shaftHalf, shaftTop, 2 * shaftHalf, headBase - shaftTop + 0.5f);
                g.FillPolygon(white, new[]
                {
                    new PointF(center - headHalf, headBase),
                    new PointF(center + headHalf, headBase),
                    new PointF(center, tip),
                });
                var tray = new RectangleF(trayLeft, trayTop, size - 2 * trayLeft, trayHeight);
                if (trayHeight < 3)
                {
                    g.FillRectangle(white, tray);
                }
                else
                {
                    using (var path = RoundedRectangle(tray, trayHeight / 2))
                    {
                        g.FillPath(white, path);
                    }
                }
            }
        }
        return bitmap;
    }

    static GraphicsPath RoundedRectangle(RectangleF r, float radius)
    {
        var d = 2 * radius;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    static byte[] Png(Bitmap bitmap)
    {
        using (var stream = new MemoryStream())
        {
            bitmap.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }
    }

    // An icon bitmap: a BITMAPINFOHEADER with twice the height, the colour rows bottom-up as BGRA with straight
    // alpha, then the 1-bit AND mask (set where the icon is transparent, for readers that ignore alpha).
    static byte[] Dib(Bitmap bitmap)
    {
        var size = bitmap.Width;
        var maskStride = (size + 31) / 32 * 4;
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(40);
            writer.Write(size);
            writer.Write(size * 2);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(0);
            writer.Write(size * size * 4 + maskStride * size);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            for (var y = size - 1; y >= 0; y--)
            {
                for (var x = 0; x < size; x++)
                {
                    var c = bitmap.GetPixel(x, y);
                    writer.Write(c.B);
                    writer.Write(c.G);
                    writer.Write(c.R);
                    writer.Write(c.A);
                }
            }
            for (var y = size - 1; y >= 0; y--)
            {
                var row = new byte[maskStride];
                for (var x = 0; x < size; x++)
                {
                    if (bitmap.GetPixel(x, y).A == 0)
                    {
                        row[x / 8] |= (byte)(0x80 >> (x % 8));
                    }
                }
                writer.Write(row);
            }
            writer.Flush();
            return stream.ToArray();
        }
    }
}
'@

[AppIconMaker]::Write($output)
Write-Host "Wrote $output ($((Get-Item $output).Length) bytes)"

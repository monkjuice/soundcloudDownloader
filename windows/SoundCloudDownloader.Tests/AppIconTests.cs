namespace SoundCloudDownloader.Tests;

[TestClass]
public class AppIconTests
{
    [TestMethod]
    public void EmbedsTheIconInEverySizeWindowsUses()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream(AppIcon.ResourceName);
        Assert.IsNotNull(stream, "AppIcon.ico isn't embedded");
        using var reader = new BinaryReader(stream);
        Assert.AreEqual(0, reader.ReadUInt16());
        Assert.AreEqual(1, reader.ReadUInt16(), "not an .ico file");
        var count = reader.ReadUInt16();
        var sizes = new List<int>();
        for (var i = 0; i < count; i++)
        {
            var width = reader.ReadByte();
            reader.ReadBytes(15);
            sizes.Add(width == 0 ? 256 : width);
        }
        CollectionAssert.AreEqual(new[] { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 }, sizes);
    }

    [TestMethod]
    public void DrawsTheOrangeTileWithAWhiteArrow()
    {
        using var icon = AppIcon.Load();
        using var small = new Icon(icon, 16, 16);
        using var bitmap = small.ToBitmap();
        Assert.AreEqual(new Size(16, 16), bitmap.Size);

        Assert.AreEqual(0, bitmap.GetPixel(0, 0).A, "the corner is transparent");
        var tile = bitmap.GetPixel(3, 8);
        Assert.AreEqual(255, tile.A);
        Assert.AreEqual(255, tile.R);
        Assert.IsTrue(tile.G is > 60 and < 170 && tile.B < 60, $"the tile is orange, not {tile}");
        var arrow = bitmap.GetPixel(8, 6);
        Assert.AreEqual(Color.FromArgb(255, 255, 255, 255).ToArgb(), arrow.ToArgb(), "the arrow's shaft is white");
    }
}

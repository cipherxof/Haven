namespace Avalonia3DControl.Materials
{
    /// <summary>The picture of a model. Models that have the same one share it on the graphics card.</summary>
    /// <param name="FourCc">9 is DXT1, 10 is DXT3 and 11 is DXT5.</param>
    public sealed record ModelTexture(int Width, int Height, ushort FourCc, byte[] Data);
}

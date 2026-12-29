namespace Avalonia3DControl.Materials
{
    /// <summary>The picture of a model. Models that have the same one share it on the graphics card.</summary>
    /// <param name="FourCc">9 is DXT1, 10 is DXT3 and 11 is DXT5, or <see cref="Rgba"/>.</param>
    public sealed record ModelTexture(int Width, int Height, ushort FourCc, byte[] Data)
    {
        /// <summary>Pixels of four bytes, for pictures that Haven draws itself. No file of the game has this number.</summary>
        public const ushort Rgba = ushort.MaxValue;
    }
}

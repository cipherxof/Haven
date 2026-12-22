using System.Buffers.Binary;
using System.Text;
using HavenStudio.Extensions;
using HavenStudio.Formats.Zon;

namespace HavenStudio.Tests.TestSupport;

/// <summary>Direct encoders from documented offsets; BE fixtures never use the production converter.</summary>
internal static class NavigationFixtures
{
    public static byte[] Zon(Endianness endian = Endianness.Little)
    {
        byte[] data = new byte[0x1BC];
        void U32(int o, uint v) => Write32(data, o, v, endian);
        void U16(int o, ushort v) => Write16(data, o, v, endian);
        void F(int o, float v) => U32(o, BitConverter.SingleToUInt32Bits(v));
        U32(0, ZonFile.ArcadeVersion); U32(4, (uint)data.Length); U32(8, 1); U32(12, 16);
        U32(16, 0); U32(20, 0x123456); U16(24, 3); U16(26, 3); U32(28, 0x1B0); U32(32, 0x24);
        for (int n = 0; n < 3; n++)
        {
            int o = 0x24 + n * 0x84;
            U16(o, (ushort)n); data[o + 3] = 2;
            U32(o + 4, (uint)(0xA000 + n)); U32(o + 8, 0x81000000);
            int slot = 0;
            for (int target = 0; target < 3; target++)
            {
                if (target == n) continue;
                int l = o + 12 + slot++ * 8;
                data[l] = (byte)target; data[l + 1] = 0xA5;
                U32(l + 4, (uint)((n + target) switch { 1 => 10, 2 => 40, _ => 20 }));
            }
            // Inactive slots contain intentional opaque bits which must survive property edits.
            for (int l = 2; l < 12; l++) U32(o + 12 + l * 8, 0xDEADBEEF);
            F(o + 0x6C, n * 100); F(o + 0x70, n == 2 ? 500 : 0);
            F(o + 0x78, 10); F(o + 0x7C, 20); F(o + 0x80, 30);
        }
        U32(0x1B0, 10); U32(0x1B4, 30); U32(0x1B8, 20);
        return data;
    }

    public static byte[] Nv2(Endianness endian = Endianness.Little)
    {
        // Three leaves: x<0 lower floor, x>0 lower floor, and y>50 upper floor.
        // The upper cell has no links. Branch decisions are calculable without the parser.
        byte[] data = new byte[0x1B0];
        void U32(int o, uint v) => Write32(data, o, v, endian);
        void U16(int o, ushort v) => Write16(data, o, v, endian);
        void F(int o, float v) => U32(o, BitConverter.SingleToUInt32Bits(v));
        U16(0, 0x050C); U32(4, (uint)data.Length - 16);
        Encoding.ASCII.GetBytes("GROP").CopyTo(data, 16); U32(20, (uint)data.Length - 32);
        U16(0x2C, 3); U16(0x2E, 2); U32(0x30, 100); U32(0x34, 0x77);
        Encoding.ASCII.GetBytes("BSPN").CopyTo(data, 0x50); U32(0x54, 0x150);
        const int bsp = 0x60;
        U32(bsp + 4, 5); U32(bsp + 8, 0x20); U32(bsp + 12, 0xA0); U32(bsp + 16, 0x13C);
        void Plane(int index, ushort positive, ushort negative, float nx, float ny, float nz, float distance, int leaf)
        {
            int o = bsp + 0x20 + index * 24;
            U16(o, positive); U16(o + 2, negative); F(o + 4, nx); F(o + 8, ny); F(o + 12, nz);
            F(o + 16, distance); U32(o + 20, unchecked((uint)leaf));
        }
        Plane(0, 4, 1, 0, 1, 0, 50, -1);
        Plane(1, 3, 2, 1, 0, 0, 0, -1);
        Plane(2, 0, 0, 0, 0, 0, 0, 0); Plane(3, 0, 0, 0, 0, 0, 0, 1); Plane(4, 0, 0, 0, 0, 0, 0, 2);
        U32(bsp + 0xA0, 0xB0); U32(bsp + 0xA4, 0xE8); U32(bsp + 0xA8, 0x120);
        for (int cell = 0; cell < 3; cell++)
        {
            int o = bsp + new[] { 0xB0, 0xE8, 0x120 }[cell];
            U32(o + 4, cell == 2 ? 0u : 1u);
            data[o + 8] = 0xA1; data[o + 9] = 0xB2; data[o + 10] = 0xC3; data[o + 11] = 0xD4;
            if (cell == 2) continue;
            o += 12;
            U32(o, cell == 0 ? 101u : 100u); U32(o + 4, cell == 0 ? 0u : 2u); U32(o + 8, 0xFACE1234);
            F(o + 0x18, cell == 0 ? 1 : -1); F(o + 0x24, 5); F(o + 0x28, 10);
        }
        return data;
    }
    public static void Write32(byte[] data, int offset, uint value, Endianness endian)
    {
        if (endian == Endianness.Big) BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
        else BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
    }
    public static void Write16(byte[] data, int offset, ushort value, Endianness endian)
    {
        if (endian == Endianness.Big) BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset), value);
        else BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
    }
}

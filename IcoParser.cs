using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Preon
{
    /// <summary>
    /// Dependency-free ICO file parser. Parses ICONDIR + ICONDIRENTRY structures and
    /// converts them to Win32 GRPICONDIR + GRPICONDIRENTRY for native PE resource
    /// injection. Supports both classic DIB and PNG-compressed icon images.
    /// </summary>
    public static class IcoParser
    {
        private static readonly byte[] PngSignature = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        public static IcoFile Parse(string iconFile)
        {
            if (string.IsNullOrEmpty(iconFile))
                throw new ArgumentNullException(nameof(iconFile));
            if (!File.Exists(iconFile))
                throw new FileNotFoundException($"ICO file not found: {iconFile}", iconFile);

            using (var fs = new FileStream(iconFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                return Parse(fs);
        }

        public static IcoFile Parse(Stream stream)
        {
            if (stream == null)
                throw new ArgumentNullException(nameof(stream));

            using (var reader = new BinaryReader(stream, Encoding.Default, leaveOpen: true))
            {
                if (stream.Length < 6)
                    throw new InvalidDataException("File too small to be a valid ICO file.");

                ushort reserved = reader.ReadUInt16();
                ushort type = reader.ReadUInt16();
                ushort count = reader.ReadUInt16();

                if (reserved != 0)
                    throw new InvalidDataException($"Invalid ICO reserved field: expected 0, got {reserved}.");
                if (type != 1 && type != 2)
                    throw new InvalidDataException($"Unsupported ICO type: expected 1 (icon) or 2 (cursor), got {type}.");
                if (type == 2)
                    throw new InvalidDataException("Cursor (.cur) files are not supported. Please provide an .ico file.");
                if (count == 0)
                    throw new InvalidDataException("ICO file contains no images.");

                var entries = new IcoDirEntry[count];
                for (int i = 0; i < count; i++)
                {
                    if (stream.Position + 16 > stream.Length)
                        throw new InvalidDataException($"Truncated ICONDIRENTRY at index {i}.");

                    entries[i] = new IcoDirEntry
                    {
                        Width = reader.ReadByte(),
                        Height = reader.ReadByte(),
                        ColorCount = reader.ReadByte(),
                        Reserved = reader.ReadByte(),
                        Planes = reader.ReadUInt16(),
                        BitCount = reader.ReadUInt16(),
                        BytesInRes = reader.ReadUInt32(),
                        ImageOffset = reader.ReadUInt32()
                    };
                }

                var images = new List<IconImage>(count);
                for (int i = 0; i < count; i++)
                {
                    var entry = entries[i];
                    if (entry.ImageOffset + entry.BytesInRes > (uint)stream.Length)
                        throw new InvalidDataException($"Icon image {i} extends beyond file boundary.");

                    stream.Position = entry.ImageOffset;
                    byte[] imageData = reader.ReadBytes((int)entry.BytesInRes);
                    if (imageData.Length != entry.BytesInRes)
                        throw new InvalidDataException($"Failed to read full image data for icon {i}.");

                    images.Add(new IconImage
                    {
                        Id = 0,
                        Width = entry.Width == 0 ? 256 : entry.Width,
                        Height = entry.Height == 0 ? 256 : entry.Height,
                        ColorCount = entry.ColorCount,
                        Planes = entry.Planes,
                        BitCount = entry.BitCount,
                        BytesInRes = entry.BytesInRes,
                        IsPng = IsPngData(imageData),
                        Data = imageData
                    });
                }

                return new IcoFile
                {
                    Reserved = reserved,
                    Type = type,
                    Count = count,
                    Entries = entries,
                    Images = images
                };
            }
        }

        public static byte[] BuildGroupIconResource(IcoFile ico)
        {
            if (ico == null)
                throw new ArgumentNullException(nameof(ico));
            if (ico.Images == null || ico.Images.Count == 0)
                throw new InvalidDataException("ICO file has no images to build group resource from.");

            int totalSize = 6 + (14 * ico.Images.Count);
            byte[] buffer = new byte[totalSize];

            using (var ms = new MemoryStream(buffer))
            using (var writer = new BinaryWriter(ms, Encoding.Default))
            {
                writer.Write(ico.Reserved);
                writer.Write(ico.Type);
                writer.Write((ushort)ico.Images.Count);

                foreach (var img in ico.Images)
                {
                    writer.Write(img.Width == 256 ? (byte)0 : (byte)img.Width);
                    writer.Write(img.Height == 256 ? (byte)0 : (byte)img.Height);
                    writer.Write(img.ColorCount);
                    writer.Write((byte)0);
                    writer.Write(img.Planes);
                    writer.Write(img.BitCount);
                    writer.Write(img.BytesInRes);
                    writer.Write((ushort)img.Id);
                }
            }

            return buffer;
        }

        /// <summary>Builds a single-frame ICO file from a PNG image.</summary>
        public static IcoFile BuildPngIcon(byte[] pngData, int width, int height)
        {
            if (pngData == null)
                throw new ArgumentNullException(nameof(pngData));
            if (width <= 0 || height <= 0)
                throw new ArgumentOutOfRangeException("Width and height must be positive.");

            var image = new IconImage
            {
                Id = 1,
                Width = width,
                Height = height,
                ColorCount = 0,
                Planes = 1,
                BitCount = 32,
                BytesInRes = (uint)pngData.Length,
                IsPng = true,
                Data = pngData
            };

            return new IcoFile
            {
                Reserved = 0,
                Type = 1,
                Count = 1,
                Entries = new IcoDirEntry[0],
                Images = new List<IconImage> { image }
            };
        }

        private static bool IsPngData(byte[] data)
        {
            if (data == null || data.Length < PngSignature.Length)
                return false;
            for (int i = 0; i < PngSignature.Length; i++)
                if (data[i] != PngSignature[i])
                    return false;
            return true;
        }
    }

    /// <summary>Represents a parsed ICO file with all its icon images.</summary>
    public class IcoFile
    {
        public ushort Reserved { get; set; }
        public ushort Type { get; set; }
        public ushort Count { get; set; }
        public IcoDirEntry[] Entries { get; set; }
        public List<IconImage> Images { get; set; }
    }

    /// <summary>Raw ICONDIRENTRY structure as stored in the ICO file.</summary>
    public struct IcoDirEntry
    {
        public byte Width { get; set; }
        public byte Height { get; set; }
        public byte ColorCount { get; set; }
        public byte Reserved { get; set; }
        public ushort Planes { get; set; }
        public ushort BitCount { get; set; }
        public uint BytesInRes { get; set; }
        public uint ImageOffset { get; set; }
    }

    /// <summary>A single icon image extracted from an ICO file.</summary>
    public class IconImage
    {
        public int Id { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public byte ColorCount { get; set; }
        public ushort Planes { get; set; }
        public ushort BitCount { get; set; }
        public uint BytesInRes { get; set; }
        public bool IsPng { get; set; }
        public byte[] Data { get; set; }
    }
}

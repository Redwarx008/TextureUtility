using Avalonia.Controls;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

public class MinMaxMap
{
    // [min, max]
    public ushort[] _data;

    public int Width;
    public int Height;

    private MinMaxMap(int dimX, int dimY)
    {
        Width = dimX;
        Height = dimY;
        _data = new ushort[dimX * dimY * 2];
    }

    public static void SaveAll(MinMaxMap[] maps, int leafNodeSize, string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
        using var writer = new BinaryWriter(fs);

        writer.Write(maps.Length);
        writer.Write(leafNodeSize);

        foreach (var map in maps)
        {
            writer.Write(map.Width);
            writer.Write(map.Height);

            ReadOnlySpan<byte> byteView = MemoryMarshal.AsBytes(map._data.AsSpan());
            writer.Write(byteView);
        }
    }

    public static MinMaxMap[] LoadAll(string filePath, out int leafNodeSize)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("File not found", filePath);

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
        using var reader = new BinaryReader(fs);

        int count = reader.ReadInt32();
        leafNodeSize = reader.ReadInt32();

        var maps = new MinMaxMap[count];

        for (int i = 0; i < count; i++)
        {
            int width = reader.ReadInt32();
            int height = reader.ReadInt32();
            var map = new MinMaxMap(width, height);

            Span<byte> byteView = MemoryMarshal.AsBytes(map._data.AsSpan());

            // 直接读取数据填充到 float[] 的内存中
            // 现代 BinaryReader.Read(Span<byte>) 会处理循环读取，确保填满
            int bytesRead = reader.Read(byteView);

            // 安全检查：确保读够了字节数
            if (bytesRead != byteView.Length)
            {
                throw new EndOfStreamException($"Expected {byteView.Length} bytes but read {bytesRead} at LOD {i}");
            }
            maps[i] = map;
        }
        return maps;
    }
    public static MinMaxMap[] Generate(string inputPath, int baseChunkSize, int mipCount)
    {
        using Image<L16> heightMapImage = SixLabors.ImageSharp.Image.Load<L16>(inputPath);
        int mapWidth = heightMapImage.Width;
        int mapHeight = heightMapImage.Height;

        ushort[] rawHeights = new ushort[mapWidth * mapHeight];

        heightMapImage.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; ++y)
            {
                var pixelRow = accessor.GetRowSpan(y);
                for (int x = 0; x < accessor.Width; x++)
                {
                    rawHeights[x + y * mapWidth] = pixelRow[x].PackedValue;
                }
            }
        });

        int baseDimX = (mapWidth - 1 + baseChunkSize - 1) / baseChunkSize;
        int baseDimY = (mapHeight - 1 + baseChunkSize - 1) / baseChunkSize;

        var maps = new MinMaxMap[mipCount];
        maps[0] = new MinMaxMap(baseDimX, baseDimY);

        Action<ushort[]> InitBaseMinMaxErrorMap = (inputData) =>
        {
            // chunkVertices 表示每个 chunk 的顶点数 = baseChunkSize + 1
            int chunkVertices = baseChunkSize + 1;
            int chunkY = baseDimY;
            int chunkX = baseDimX;

            Parallel.For(0, chunkY, yChunkIndex =>
            {
                int y = yChunkIndex * baseChunkSize;

                for (int xChunkIndex = 0; xChunkIndex < chunkX; ++xChunkIndex)
                {
                    int x = xChunkIndex * baseChunkSize;
                    // sizeX/Y 表示顶点的数量（count），不是范围的末索引。
                    int sizeX = Math.Min(chunkVertices, mapWidth - x);
                    int sizeY = Math.Min(chunkVertices, mapHeight - y);

                    GetAreaMinMaxHeight(rawHeights, mapWidth, mapHeight, x, y, sizeX, sizeY, out ushort minHeight, out ushort maxHeight);

                    int index = xChunkIndex + yChunkIndex * chunkX;
                    inputData[index * 2] = minHeight;
                    inputData[index * 2 + 1] = maxHeight;
                }
            });
        };

        InitBaseMinMaxErrorMap(maps[0]._data);

        for (int i = 1; i < mipCount; ++i)
        {
            maps[i] = CreateFromHigherDetail(maps[i - 1]);
        }
        return maps;
    }

    private static MinMaxMap CreateFromHigherDetail(MinMaxMap higherDetail)
    {
        int srcDimX = higherDetail.Width;
        int srcDimY = higherDetail.Height;

        int dimX = (srcDimX + 1) >> 1;
        int dimY = (srcDimY + 1) >> 1;

        var dst = new MinMaxMap(dimX, dimY);

        Parallel.For(0, dimY, dstY =>
        {
            for (int dstX = 0; dstX < dimX; ++dstX)
            {
                int dstIndex = dstX + dstY * dimX;
                ushort min = ushort.MaxValue;
                ushort max = ushort.MinValue;

                // 遍历 2x2 的子节点
                for (int dy = 0; dy < 2; ++dy)
                {
                    for (int dx = 0; dx < 2; ++dx)
                    {
                        int srcX = (dstX << 1) + dx;
                        int srcY = (dstY << 1) + dy;

                        // 边界检查：确保源节点存在
                        if (srcX < srcDimX && srcY < srcDimY)
                        {
                            int srcIndex = srcX + srcY * srcDimX;

                            min = (ushort)Math.Min(min, higherDetail._data[srcIndex * 2]);
                            max = (ushort)Math.Max(max, higherDetail._data[srcIndex * 2 + 1]);
                        }
                    }
                }
                dst._data[dstIndex * 2] = min;
                dst._data[dstIndex * 2 + 1] = max;
            }
        });

        return dst;
    }

    private static void GetAreaMinMaxHeight(ushort[] rawHeights, int mapW, int mapH, int startX, int startY, int sizeX, int sizeY,
    out ushort minHeight, out ushort maxHeight)
    {
        ushort min = ushort.MaxValue;
        ushort max = ushort.MinValue;

        int endX = startX + sizeX - 1;
        int endY = startY + sizeY - 1;

        int safeStartY = Math.Clamp(startY, 0, mapH - 1);
        int safeEndY = Math.Clamp(endY, 0, mapH - 1);
        int safeStartX = Math.Clamp(startX, 0, mapW - 1);
        int safeEndX = Math.Clamp(endX, 0, mapW - 1);

        for (int y = safeStartY; y <= safeEndY; y++)
        {
            int rowBase = y * mapW;
            for (int x = safeStartX; x <= safeEndX; x++)
            {
                ushort height = rawHeights[x + rowBase];
                if (height < min) min = height;
                if (height > max) max = height;
            }
        }

        minHeight = min;
        maxHeight = max;
    }
}

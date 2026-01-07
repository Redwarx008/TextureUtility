using Avalonia.Controls;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

public class MinMaxErrorMap
{
    // [min, max, error]
    // 这里的数值范围是 0.0 - 65535.0 (对应 L16)
    public float[] _data;

    public int Width;
    public int Height;

    private MinMaxErrorMap(int dimX, int dimY)
    {
        Width = dimX;
        Height = dimY;
        _data = new float[dimX * dimY * 3];
    }

    public static void SaveAll(MinMaxErrorMap[] maps, string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
        using var writer = new BinaryWriter(fs);

        writer.Write(maps.Length); // 写入层级数

        foreach (var map in maps)
        {
            writer.Write(map.Width);
            writer.Write(map.Height);

            // 极速写入：直接内存拷贝
            int byteCount = map._data.Length * 4;
            ReadOnlySpan<byte> byteView = MemoryMarshal.AsBytes(map._data.AsSpan());
            writer.Write(byteView);
        }
    }

    public static MinMaxErrorMap[] LoadAll(string filePath)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("File not found", filePath);

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
        using var reader = new BinaryReader(fs);

        int count = reader.ReadInt32();
        var maps = new MinMaxErrorMap[count];

        for (int i = 0; i < count; i++)
        {
            int width = reader.ReadInt32();
            int height = reader.ReadInt32();
            var map = new MinMaxErrorMap(width, height);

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
    public static MinMaxErrorMap[] Generate(string inputPath, int baseChunkSize, int lodLevelCount)
    {
        Image<L16> heightMapImage = SixLabors.ImageSharp.Image.Load<L16>(inputPath);
        int mapWidth = heightMapImage.Width;
        int mapHeight = heightMapImage.Height;

        // 步骤 1: 将图像数据转为 float 数组 (0.0 - 65535.0)
        // 这样做是为了线程安全和并行计算性能
        float[] rawHeights = new float[mapWidth * mapHeight];

        heightMapImage.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; ++y)
            {
                var pixelRow = accessor.GetRowSpan(y);
                for (int x = 0; x < accessor.Width; x++)
                {
                    // 直接取 PackedValue (ushort)，不乘 Scale
                    rawHeights[x + y * mapWidth] = (float)pixelRow[x].PackedValue;
                }
            }
        });

        // 步骤 2: 初始化数组
        int baseDimX = (mapWidth - 1 + baseChunkSize - 1) / baseChunkSize;
        int baseDimY = (mapHeight - 1 + baseChunkSize - 1) / baseChunkSize;

        var maps = new MinMaxErrorMap[lodLevelCount];
        maps[0] = new MinMaxErrorMap(baseDimX, baseDimY);

        Action<float[]> InitBaseMinMaxErrorMap = (inputData) =>
        {
            // chunkVertices 表示每个 chunk 的顶点数 = baseChunkSize + 1
            int chunkVertices = baseChunkSize + 1;
            int chunkY = (int)Math.Ceiling(mapHeight / (float)baseChunkSize);
            int chunkX = (int)Math.Ceiling(mapWidth / (float)baseChunkSize);

            Parallel.For(0, chunkY, yChunkIndex =>
            {
                int y = yChunkIndex * baseChunkSize;

                for (int xChunkIndex = 0; xChunkIndex < chunkX; ++xChunkIndex)
                {
                    int x = xChunkIndex * baseChunkSize;
                    // sizeX/Y 表示顶点的数量（count），不是范围的末索引。
                    int sizeX = Math.Min(chunkVertices, mapWidth - x);
                    int sizeY = Math.Min(chunkVertices, mapHeight - y);

                    GetAreaMinMaxHeight(rawHeights, mapWidth, mapHeight, x, y, sizeX, sizeY, out float minHeight, out float maxHeight);
                    float error = CalculateGeometricError(rawHeights, mapWidth, mapHeight, x, y, sizeX, sizeY, 0);

                    int index = xChunkIndex + yChunkIndex * chunkX;
                    inputData[index * 3] = minHeight;
                    inputData[index * 3 + 1] = maxHeight;
                    inputData[index * 3 + 2] = error;
                }
            });
        };

        InitBaseMinMaxErrorMap(maps[0]._data);

        // 递归生成更高 LOD 级别（必须串行）
        for (int i = 1; i < lodLevelCount; ++i)
        {
            // CreateFromHigherDetail 现在是并行化的，但它本身必须在串行循环中调用
            maps[i] = CreateFromHigherDetail(rawHeights, mapWidth, mapHeight, maps[i - 1], i, baseChunkSize);
        }
        return maps;
    }

    private static MinMaxErrorMap CreateFromHigherDetail(float[] rawHeights, int mapWidth, int mapHeight,
        MinMaxErrorMap higherDetail, int lodLevel, int baseChunkSize)
    {
        int srcDimX = higherDetail.Width;
        int srcDimY = higherDetail.Height;

        // 优化：使用位移操作 (Right Shift)
        int dimX = (srcDimX + 1) >> 1;
        int dimY = (srcDimY + 1) >> 1;

        var dst = new MinMaxErrorMap(dimX, dimY);

        // ----------------------------------------------------
        // Step 1: Min/Max 聚合 (并行)
        // 策略：并行遍历目标 (Dst) 贴图的行，每个线程独立计算一个目标块的 Min/Max。
        // ----------------------------------------------------

        Parallel.For(0, dimY, dstY =>
        {
            for (int dstX = 0; dstX < dimX; ++dstX)
            {
                int dstIndex = dstX + dstY * dimX;
                float min = float.MaxValue;
                float max = float.MinValue;

                // 遍历 2x2 的子节点
                for (int dy = 0; dy < 2; ++dy)
                {
                    for (int dx = 0; dx < 2; ++dx)
                    {
                        // 优化：使用位移操作 (Left Shift)
                        int srcX = (dstX << 1) + dx;
                        int srcY = (dstY << 1) + dy;

                        // 边界检查：确保源节点存在
                        if (srcX < srcDimX && srcY < srcDimY)
                        {
                            int srcIndex = srcX + srcY * srcDimX;

                            // Min/Max 聚合 (修复 Max 错误)
                            min = MathF.Min(min, higherDetail._data[srcIndex * 3]);
                            max = MathF.Max(max, higherDetail._data[srcIndex * 3 + 1]);
                        }
                    }
                }

                // 写入聚合结果 (Error 稍后计算)
                dst._data[dstIndex * 3] = min;
                dst._data[dstIndex * 3 + 1] = max;
                dst._data[dstIndex * 3 + 2] = 0; // 初始化 error 为 0
            }
        });


        // 优化：使用位移操作
        int chunkSize = baseChunkSize << lodLevel;

        Parallel.For(0, dimY, y =>
        {
            for (int x = 0; x < dimX; ++x)
            {
                // 计算当前 LOD 级别下的起始顶点坐标 (x * chunkSize, y * chunkSize)
                int startX = x * chunkSize;
                int startY = y * chunkSize;

                // 计算 sizeCount（顶点数量）
                // 我们保证 sizeCount >= 1，并且不超过地图边缘剩余顶点数量 (mapWidth - startX)
                int sizeX = Math.Max(1, Math.Min(chunkSize + 1, mapWidth - startX));
                int sizeY = Math.Max(1, Math.Min(chunkSize + 1, mapHeight - startY));


                float error = CalculateGeometricError(rawHeights, mapWidth, mapHeight, startX, startY, sizeX, sizeY, lodLevel);

                dst._data[(x + y * dimX) * 3 + 2] = error;
            }
        });

        return dst;
    }

    private static void GetAreaMinMaxHeight(float[] rawHeights, int mapW, int mapH, int startX, int startY, int sizeX, int sizeY,
    out float minHeight, out float maxHeight)
    {
        float min = float.MaxValue;
        float max = float.MinValue;

        int endX = startX + sizeX - 1;
        int endY = startY + sizeY - 1;

        for (int y = startY; y <= endY; y++)
        {
            int clampedY = Math.Clamp(y, 0, mapH - 1);
            int rowBase = clampedY * mapW;
            for (int x = startX; x <= endX; x++)
            {
                int clampedX = Math.Clamp(x, 0, mapW - 1);
                float height = rawHeights[clampedX + rowBase];
                if (height < min) min = height;
                if (height > max) max = height;
            }
        }
        // 如果区域超出了图像（极端情况），确保返回合理默认
        if (min == float.MaxValue) min = 0f;
        if (max == float.MinValue) max = 0f;

        minHeight = min;
        maxHeight = max;
    }

    // 几何误差计算 (纯数值，不带单位)
    private static float CalculateGeometricError(float[] rawHeights, int mapW, int mapH, int startX, int startY, int sizeX, int sizeY, int lod)
    {
        Debug.Assert(mapW * mapH == rawHeights.Length);

        float maxError = 0f;
        int stride = 1 << lod;
        int halfStride = stride / 2;

        // 内联一个安全的取高函数（带边界 clamp）
        float GetHeight(int x, int y)
        {
            int cx = Math.Clamp(x, 0, mapW - 1);
            int cy = Math.Clamp(y, 0, mapH - 1);
            return rawHeights[cx + cy * mapW];
        }

        for (int y = startY; y < startY + sizeY; y += stride)
        {
            for (int x = startX + halfStride; x < startX + sizeX - halfStride; x += stride)
            {
                float height = GetHeight(x, y);
                float left = GetHeight(x - halfStride, y);
                float right = GetHeight(x + halfStride, y);
                float simplifiedHeight = (left + right) / 2;
                float error = MathF.Abs(simplifiedHeight - height);
                maxError = MathF.Max(maxError, error);
            }
        }

        for (int y = startY + halfStride; y < startY + sizeY - halfStride; y += stride)
        {
            for (int x = startX; x < startX + sizeX; x += stride)
            {
                float height = GetHeight(x, y);
                float up = GetHeight(x, y + halfStride);
                float down = GetHeight(x, y - halfStride);
                float simplifiedHeight = (up + down) / 2;
                float error = Math.Abs(simplifiedHeight - height);
                maxError = Math.Max(maxError, error);
            }
        }

        for (int y = startY + halfStride; y < startY + sizeY - halfStride; y += stride)
        {
            for (int x = startX + halfStride; x < startX + sizeX - halfStride; x += stride)
            {
                float height = GetHeight(x, y);
                float upLeft = GetHeight(x - halfStride, y + halfStride);
                float downRight = GetHeight(x + halfStride, y - halfStride);
                float simplifiedHeight = (upLeft + downRight) / 2;
                float error = Math.Abs(simplifiedHeight - height);
                maxError = Math.Max(maxError, error);
            }
        }
        return maxError;
    }

}
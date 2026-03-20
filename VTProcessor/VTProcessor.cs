using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using System;
using System.Numerics;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tool
{
    // 定义支持的像素格式
    public enum VTFormat : int
    {
        Rgba32 = 0, // 4 bytes/pixel: 颜色、原始法线
        L16 = 1,    // 2 bytes/pixel: 16位高度图 (Luminance 16)
        Rg32 = 2,   // 4 bytes/pixel: 2通道32位浮点 (用于压缩法线或高精度数据)
        R8 = 3      // 1 byte/pixel: 8位单通道 (用于 SplatMap 等)
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct VTHeader
    {
        public int Width;
        public int Height;
        public int TileSize;   // T (e.g., 128)
        public int Padding;   // P (e.g., 2)
        public int BytesPerPixel; // S (Bytes per Pixel, fixed)
        public int Mipmaps;
    }

    public class VTProcessor
    {
        private static int _processedTilesCount = 0;

        // 外部调用方法：颜色/法线贴图 (RGBA32)
        public static void ProcessColorMap(string input, string output, int mipLevels, int tileSize, int padding, IProgress<int>? progress = null)
        {
            Process<Rgba32>(input, output, mipLevels, tileSize, padding, progress);
        }

        // 外部调用方法：高精度高度图 (L16)
        public static void ProcessHeightMap(string input, string output, int mipLevels, int tileSize, int padding, IProgress<int>? progress = null)
        {
            Process<L16>(input, output, mipLevels, tileSize, padding, progress);
        }

        public static void ProcessNormalMap(string input, string output, int mipLevels, int tileSize, int padding, IProgress<int>? progress = null)
        {
            Process<Rg32>(input, output, mipLevels, tileSize, padding, progress);
        }

        public static void Process<TPixel>(
            string inputPath, string outputPath,
            int mipLevels, int tileSize, int padding,
            IProgress<int>? progress)
            where TPixel : unmanaged, IPixel<TPixel>
        {
            _processedTilesCount = 0;

            int bytesPerPixel = Unsafe.SizeOf<TPixel>();
            int paddedTileSize = tileSize + padding * 2;

            using var sourceImageL0 = Image.Load<TPixel>(inputPath);
            Image<TPixel> currentMipSource = sourceImageL0;

            using (var fs = new FileStream(outputPath, FileMode.Create))
            using (var writer = new BinaryWriter(fs))
            {
                // 写文件头
                VTHeader header = new VTHeader()
                {
                    Width = currentMipSource.Width,
                    Height = currentMipSource.Height,
                    TileSize = tileSize,
                    Padding = padding,
                    BytesPerPixel = bytesPerPixel,
                    Mipmaps = mipLevels
                };

                WriteHeader(writer, header);

                for (int mip = 0; mip < mipLevels; mip++)
                {
                    int w = currentMipSource.Width;
                    int h = currentMipSource.Height;

                    WriteMipLevelTiles(
                        writer,
                        currentMipSource,
                        mip,
                        w, h,
                        tileSize, padding,
                        progress
                    );

                    // 生成下一级 Mip
                    if (mip < mipLevels - 1)
                    {
                        Image<TPixel> nextMipSource = GenerateNextMipRoundUp(currentMipSource);

                        if (currentMipSource != sourceImageL0)
                            currentMipSource.Dispose();

                        currentMipSource = nextMipSource;
                    }
                }
            }
        }
        /// <summary>
        /// NVIDIA Rounding Up Mipmap Generator
        /// 论文引用: NVIDIA Technical Report "Non-Power-of-Two Mipmap Creation" [Guthe et al.]
        /// </summary>
        private static Image<TPixel> GenerateNextMipRoundUp<TPixel>(Image<TPixel> source)
            where TPixel : unmanaged, IPixel<TPixel>
        {
            int srcW = source.Width;
            int srcH = source.Height;

            // 1. 计算目标尺寸 (Rounding Up: Ceil(dim / 2.0))
            // 逻辑：(dim + 1) / 2 等价于 ceil(dim / 2.0) for integers
            int dstW = (srcW + 1) / 2;
            int dstH = (srcH + 1) / 2;

            // 2. 终止条件：如果是 1x1，则停止
            if (dstW == srcW && dstH == srcH)
                return source.Clone(); // 或者返回 null 表示结束

            // ==========================================================
            // Pass 1: Horizontal Resize (Source -> Temp)
            // 尺寸: [srcW, srcH] -> [dstW, srcH]
            // ==========================================================
            var tempImg = new Image<TPixel>(dstW, srcH);

            // 如果宽度没变（例如 1->1），直接拷贝
            if (dstW == srcW)
            {
                source.ProcessPixelRows(tempImg, (srcAccessor, dstAccessor) =>
                {
                    for (int y = 0; y < srcH; y++)
                    {
                        srcAccessor.GetRowSpan(y).CopyTo(dstAccessor.GetRowSpan(y));
                    }
                });
            }
            else
            {
                // 判断是偶数还是奇数源宽度
                bool isOddW = (srcW % 2 != 0);
                // 奇数情况: srcW = 2*dstW - 1 (NVIDIA Round Up Case)
                // 偶数情况: srcW = 2*dstW     (Standard Box Case)

                Parallel.For(0, srcH, y =>
                {
                    var srcRow = source.DangerousGetPixelRowMemory(y).Span;
                    var dstRow = tempImg.DangerousGetPixelRowMemory(y).Span;

                    if (isOddW)
                    {
                        // Nvidia Polyphase Filter (Weights depend on X)
                        float invDiv = 1.0f / (2.0f * dstW - 1.0f);
                        for (int x = 0; x < dstW; x++)
                        {
                            // Weights calculation 
                            float w0 = (dstW - x - 1) * invDiv;
                            float w1 = dstW * invDiv;
                            float w2 = x * invDiv;

                            // Samples: 2x-1, 2x, 2x+1
                            int idx1 = 2 * x - 1;
                            int idx2 = 2 * x;
                            int idx3 = 2 * x + 1;

                            // Clamp indices (Edge handling)
                            if (idx1 < 0) idx1 = 0;
                            if (idx3 >= srcW) idx3 = srcW - 1;

                            Vector4 v1 = srcRow[idx1].ToVector4();
                            Vector4 v2 = srcRow[idx2].ToVector4();
                            Vector4 v3 = srcRow[idx3].ToVector4();

                            Vector4 result = v1 * w0 + v2 * w1 + v3 * w2;

                            TPixel p = new TPixel();
                            p.FromVector4(result);
                            dstRow[x] = p;
                        }
                    }
                    else
                    {
                        // Standard Box Filter (0.5, 0.5)
                        for (int x = 0; x < dstW; x++)
                        {
                            Vector4 v1 = srcRow[2 * x].ToVector4();
                            Vector4 v2 = srcRow[2 * x + 1].ToVector4();

                            TPixel p = new TPixel();
                            p.FromVector4((v1 + v2) * 0.5f);
                            dstRow[x] = p;
                        }
                    }
                });
            }

            // ==========================================================
            // Pass 2: Vertical Resize (Temp -> Dest)
            // 尺寸: [dstW, srcH] -> [dstW, dstH]
            // ==========================================================
            var finalImg = new Image<TPixel>(dstW, dstH);

            if (dstH == srcH)
            {
                // 高度没变，直接拷贝 Temp 到 Final
                tempImg.ProcessPixelRows(finalImg, (srcAccessor, dstAccessor) =>
                {
                    for (int y = 0; y < srcH; y++)
                        srcAccessor.GetRowSpan(y).CopyTo(dstAccessor.GetRowSpan(y));
                });
            }
            else
            {
                bool isOddH = (srcH % 2 != 0);

                Parallel.For(0, dstH, dy =>
                {
                    var dstRow = finalImg.DangerousGetPixelRowMemory(dy).Span;

                    if (isOddH)
                    {
                        // Nvidia Polyphase Filter Logic for Y
                        float invDiv = 1.0f / (2.0f * dstH - 1.0f);

                        // Weights constant for the whole row
                        float w0 = (dstH - dy - 1) * invDiv;
                        float w1 = dstH * invDiv;
                        float w2 = dy * invDiv;

                        int sy1 = 2 * dy - 1;
                        int sy2 = 2 * dy;
                        int sy3 = 2 * dy + 1;

                        // Clamp Y
                        if (sy1 < 0) sy1 = 0;
                        if (sy3 >= srcH) sy3 = srcH - 1;

                        // Get Source Rows from Temp Image
                        var row1 = tempImg.DangerousGetPixelRowMemory(sy1).Span;
                        var row2 = tempImg.DangerousGetPixelRowMemory(sy2).Span;
                        var row3 = tempImg.DangerousGetPixelRowMemory(sy3).Span;

                        for (int dx = 0; dx < dstW; dx++)
                        {
                            Vector4 v1 = row1[dx].ToVector4();
                            Vector4 v2 = row2[dx].ToVector4();
                            Vector4 v3 = row3[dx].ToVector4();

                            Vector4 result = v1 * w0 + v2 * w1 + v3 * w2;

                            TPixel p = new TPixel();
                            p.FromVector4(result);
                            dstRow[dx] = p;
                        }
                    }
                    else
                    {
                        // Standard Box Filter Y
                        int sy1 = 2 * dy;
                        int sy2 = 2 * dy + 1;

                        var row1 = tempImg.DangerousGetPixelRowMemory(sy1).Span;
                        var row2 = tempImg.DangerousGetPixelRowMemory(sy2).Span;

                        for (int dx = 0; dx < dstW; dx++)
                        {
                            Vector4 v1 = row1[dx].ToVector4();
                            Vector4 v2 = row2[dx].ToVector4();

                            TPixel p = new TPixel();
                            p.FromVector4((v1 + v2) * 0.5f);
                            dstRow[dx] = p;
                        }
                    }
                });
            }

            // 清理临时 buffer
            tempImg.Dispose();

            return finalImg;
        }
        private static void WriteMipLevelTiles<TPixel>(
            BinaryWriter writer,
            Image<TPixel> currentMipSource,
            int level, int width, int height,
            int tileSize, int padding,
            IProgress<int>? progress)
            where TPixel : unmanaged, IPixel<TPixel>
        {

            int paddedTileSize = tileSize + padding * 2;

            int nTilesX = (int)Math.Ceiling(width / (float)tileSize);
            int nTilesY = (int)Math.Ceiling(height / (float)tileSize);

            //Image<TPixel>? debugImage = new Image<TPixel>(
            //    paddedTileSize * nTilesX,
            //    paddedTileSize * nTilesY);

            for (int ty = 0; ty < nTilesY; ty++)
            {
                for (int tx = 0; tx < nTilesX; tx++)
                {
                    int tileOriginX = tx * tileSize;
                    int tileOriginY = ty * tileSize;

                    // padded tile 的读取范围（自动裁边）
                    int readX = tileOriginX - padding;
                    int readY = tileOriginY - padding;

                    int readW = paddedTileSize;
                    int readH = paddedTileSize;

                    // 读取一个 tile
                    TPixel[] tilePixels = ReadTileToPixels(
                        currentMipSource,
                        readX, readY,
                        paddedTileSize, paddedTileSize);

                    // 写入 VT 文件(bin)
                    WriteTilePixels(writer, tilePixels);

                    //WriteTileIntoDebug(debugImage, tilePixels,
                    //tx * paddedTileSize,
                    //ty * paddedTileSize,
                    //paddedTileSize, paddedTileSize);

                    _processedTilesCount++;
                    progress?.Report(_processedTilesCount);
                }
            }

            //string debugName = $"mip_{level}.png";
            //debugImage.Save(debugName);
        }

        private static TPixel[] ReadTileToPixels<TPixel>(
                                                Image<TPixel> src,
                                                int readX, int readY,
                                                int w, int h)
        where TPixel : unmanaged, IPixel<TPixel>
        {
            TPixel[] tile = new TPixel[w * h];

            src.ProcessPixelRows(accessor =>
            {
                for (int oy = 0; oy < h; oy++)
                {
                    int sy = Math.Clamp(readY + oy, 0, src.Height - 1);
                    Span<TPixel> srcRow = accessor.GetRowSpan(sy);

                    for (int ox = 0; ox < w; ox++)
                    {
                        int sx = Math.Clamp(readX + ox, 0, src.Width - 1);
                        tile[oy * w + ox] = srcRow[sx];
                    }
                }
            });

            return tile;
        }

        private static void WriteTilePixels<TPixel>(
                    BinaryWriter writer, TPixel[] pixels)
                    where TPixel : unmanaged, IPixel<TPixel>
        {
            ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(pixels.AsSpan());
            writer.Write(bytes);
        }

        private static void WriteTileIntoDebug<TPixel>(
                                    Image<TPixel> dst,
                                    TPixel[] tilePixels,
                                    int dstX, int dstY,
                                    int w, int h)
                                    where TPixel : unmanaged, IPixel<TPixel>
        {
            dst.ProcessPixelRows(accessor =>
            {
                for (int oy = 0; oy < h; oy++)
                {
                    int dy = dstY + oy;
                    Span<TPixel> dstRow = accessor.GetRowSpan(dy);

                    for (int ox = 0; ox < w; ox++)
                    {
                        dstRow[dstX + ox] = tilePixels[oy * w + ox];
                    }
                }
            });
        }
        private static void WriteHeader(BinaryWriter writer, VTHeader header)
        {
            ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref header, 1));
            writer.Write(bytes);
        }

    }
}

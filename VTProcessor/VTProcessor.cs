using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using System;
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
        Rg32 = 2    // 4 bytes/pixel: 2通道32位浮点 (用于压缩法线或高精度数据)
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
                    Width = sourceImageL0.Width,
                    Height = sourceImageL0.Height,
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
                        int nextW = Math.Max(1, (int)Math.Ceiling(w * 0.5));
                        int nextH = Math.Max(1, (int)Math.Ceiling(h * 0.5));

                        Image<TPixel> nextMipSource;

                        //if (typeof(TPixel) == typeof(L16))
                        //{
                        //    // Heightmap: Max mip
                        //    nextMipSource = (Image<TPixel>)(object)
                        //        GenerateHeightMaxMip((Image<L16>)(object)currentMipSource);
                        //    // Normal / Color: 常规 resize
                        //    //nextMipSource =
                        //    //    currentMipSource.Clone(ctx => ctx.Resize(nextW, nextH));
                        //}
                        //else
                        //{
                        //    // Normal / Color: 常规 resize
                        //    nextMipSource =
                        //        currentMipSource.Clone(ctx => ctx.Resize(nextW, nextH));
                        //}

                        nextMipSource =
                            currentMipSource.Clone(ctx => ctx.Resize(nextW, nextH));

                        if (currentMipSource != sourceImageL0)
                            currentMipSource.Dispose();

                        currentMipSource = nextMipSource;
                    }
                }
            }

            if (currentMipSource != sourceImageL0)
                currentMipSource.Dispose();
        }

        private static Image<L16> GenerateHeightMaxMip(Image<L16> src)
        {
            int srcW = src.Width;
            int srcH = src.Height;

            int dstW = Math.Max(1, (srcW + 1) / 2);
            int dstH = Math.Max(1, (srcH + 1) / 2);

            var dst = new Image<L16>(dstW, dstH);

            src.ProcessPixelRows(dst, (srcAcc, dstAcc) =>
            {
                for (int y = 0; y < dstH; ++y)
                {
                    Span<L16> dstRow = dstAcc.GetRowSpan(y);

                    int sy = y * 2;
                    int sy1 = Math.Min(sy + 1, srcH - 1);

                    Span<L16> srcRow0 = srcAcc.GetRowSpan(sy);
                    Span<L16> srcRow1 = srcAcc.GetRowSpan(sy1);

                    for (int x = 0; x < dstW; x++)
                    {
                        int sx = x * 2;
                        int sx1 = Math.Min(sx + 1, srcW - 1);

                        ushort h0 = srcRow0[sx].PackedValue;
                        ushort h1 = srcRow0[sx1].PackedValue;
                        ushort h2 = srcRow1[sx].PackedValue;
                        ushort h3 = srcRow1[sx1].PackedValue;

                        ushort maxH = Math.Max(
                            Math.Max(h0, h1),
                            Math.Max(h2, h3)
                        );

                        dstRow[x] = new L16(maxH);
                    }
                }
            });

            return dst;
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
        //private static void WriteSparseMipLevel<TPixel>(
        //    BinaryWriter writer,
        //    Image<TPixel> mipSource,
        //    int mip,
        //    int width, int height,
        //    int tileSize, int padding,
        //    List<PageIndexEntry> index,
        //    IProgress<int>? progress)
        //    where TPixel : unmanaged, IPixel<TPixel>
        //{
        //    int paddedTileSize = tileSize + padding * 2;

        //    int nTilesX = (width + tileSize - 1) / tileSize;
        //    int nTilesY = (height + tileSize - 1) / tileSize;

        //    for (int ty = 0; ty < nTilesY; ty++)
        //    {
        //        for (int tx = 0; tx < nTilesX; tx++)
        //        {
        //            int px = tx * tileSize;
        //            int py = ty * tileSize;

        //            int pw = Math.Min(tileSize, width - px);
        //            int ph = Math.Min(tileSize, height - py);

        //            // ❗ Sparse 关键：完全无内容的页直接跳过
        //            if (pw <= 0 || ph <= 0)
        //                continue;

        //            long offset = writer.BaseStream.Position;

        //            TPixel[] tilePixels = ReadTileToPixels(
        //                mipSource,
        //                px - padding,
        //                py - padding,
        //                paddedTileSize, //todo: 当godot支持texture_update_partitial的时候可以使用真实的size而不必填充
        //                paddedTileSize
        //            );

        //            WriteTilePixels(writer, tilePixels);

        //            int bytesPerPixel = Unsafe.SizeOf<TPixel>();

        //            index.Add(new PageIndexEntry
        //            {
        //                Mip = mip,
        //                Tx = tx,
        //                Ty = ty,
        //                Offset = offset,
        //                ByteSize = paddedTileSize * paddedTileSize * bytesPerPixel
        //            });

        //            progress?.Report(1);
        //        }
        //    }
        //}

        /// <summary>
        /// 写入文件头。
        /// </summary>
        private static void WriteHeader(BinaryWriter writer, VTHeader header)
        {
            ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref header, 1));
            writer.Write(bytes);
        }

    }
}

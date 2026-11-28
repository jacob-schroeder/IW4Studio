namespace IW4.Formats.SourceFormat.Image;

internal static partial class ImageFileReader
{
    private static ImageSourceMipLevel ReadIwi6WaveletMip(ImageStreamReader reader, long fileLength,
        ImageFileShape shape, int width, int height, int lastMip, int selected, byte format,
        ReadOnlySpan<uint> fileSizes)
    {
        int channels = format switch { 6 => 4, 7 => 3, 8 => 2, 9 or 10 => 1, _ => throw new ArgumentOutOfRangeException(nameof(format)) };
        int bytesPerPixel = channels == 3 ? 4 : channels;
        int faceCount = shape == ImageFileShape.Cube ? 6 : 1;
        int outputWidth = Math.Max(1, width >> selected), outputHeight = Math.Max(1, height >> selected);
        if ((long)outputWidth * outputHeight * faceCount * 4 > MaximumDecodedByteCount)
            throw new InvalidDataException("IWI6 wavelet mip exceeds the decoded image size limit.");
        const int headerSize = 28;
        if (fileSizes[0] != fileLength)
            throw new InvalidDataException("IWI6 wavelet length disagrees with its first picmip file size.");
        for (int index = 1; index < fileSizes.Length; index++)
            if (fileSizes[index] != 0 && (fileSizes[index] < headerSize || fileSizes[index] > fileSizes[index - 1]))
                throw new InvalidDataException("IWI6 wavelet picmip file sizes are invalid.");
        int availablePicmip = Math.Min(selected, fileSizes.Length - 1);
        if (fileSizes[availablePicmip] == 0)
            throw new InvalidDataException("IWI6 wavelet selected mip has no declared file boundary.");
        long prefixEnd = fileSizes[availablePicmip];
        if (prefixEnd < headerSize || prefixEnd > fileLength || prefixEnd - headerSize > MaximumDecodedByteCount)
            throw new InvalidDataException("IWI6 wavelet payload is outside the supported size limit.");
        byte[] payload = reader.ReadBytes(checked((int)(prefixEnd - headerSize)), "wavelet mip payload");
        var bits = new WaveletBits(payload);
        byte[][] previous = new byte[faceCount][];
        int cursor = 0;
        for (int mip = lastMip; mip >= selected; mip--)
        {
            int mipWidth = Math.Max(1, width >> mip), mipHeight = Math.Max(1, height >> mip);
            int pixels = checked(mipWidth * mipHeight);
            for (int face = 0; face < faceCount; face++)
            {
                var output = new byte[checked(pixels * bytesPerPixel)];
                if (mipWidth == 1 || mipHeight == 1)
                {
                    int rawBytes = checked(pixels * channels);
                    if (bits.Started || cursor > payload.Length - rawBytes)
                        throw new InvalidDataException("IWI6 wavelet base mip is truncated.");
                    for (int pixel = 0; pixel < pixels; pixel++)
                    {
                        Buffer.BlockCopy(payload, cursor, output, pixel * bytesPerPixel, channels);
                        cursor += channels;
                        if (channels == 3) output[pixel * bytesPerPixel + 3] = byte.MaxValue;
                    }
                }
                else
                {
                    if ((mipWidth & 1) != 0 || (mipHeight & 1) != 0)
                        throw new InvalidDataException("IWI6 wavelet 2x2 mip dimensions must be even.");
                    if (!bits.Started) bits.Start(cursor);
                    byte[] prior = previous[face] ?? throw new InvalidDataException("IWI6 wavelet mip has no base image.");
                    if (prior.Length != checked(pixels * bytesPerPixel / 4))
                        throw new InvalidDataException("IWI6 wavelet mip has inconsistent dimensions.");
                    if (bits.Read(1) != 0)
                        for (int pixel = 0; pixel < pixels / 4; pixel++)
                            for (int channel = 0; channel < channels; channel++)
                            {
                                int offset = pixel * bytesPerPixel + channel;
                                prior[offset] = unchecked((byte)(prior[offset] + DecodeWaveletValue(bits, WaveletAlpha, 9, 255)));
                            }
                    int priorWidth = mipWidth / 2;
                    for (int y = 0; y < mipHeight; y += 2)
                        for (int x = 0; x < mipWidth; x += 2)
                        {
                            int priorPixel = ((y / 2) * priorWidth + x / 2) * bytesPerPixel;
                            int first = (y * mipWidth + x) * bytesPerPixel;
                            if (channels != 1)
                            {
                                int blueParity = bits.Read(1);
                                WaveletCoefficients blue = ReadCoefficients(bits, WaveletBlue, 9, 255);
                                WriteBlock(output, first, mipWidth * bytesPerPixel, bytesPerPixel, 0,
                                    prior[priorPixel], blue, blueParity);
                                if (channels >= 3)
                                    for (int channel = 1; channel <= 2; channel++)
                                    {
                                        int parity = bits.Read(1);
                                        WaveletCoefficients color = blue + ReadCoefficients(bits, WaveletRedGreen, 10, 510);
                                        WriteBlock(output, first, mipWidth * bytesPerPixel, bytesPerPixel, channel,
                                            prior[priorPixel + channel], color, parity);
                                    }
                            }
                            if (channels == 3)
                            {
                                output[first + 3] = output[first + bytesPerPixel + 3] =
                                    output[first + mipWidth * bytesPerPixel + 3] =
                                    output[first + mipWidth * bytesPerPixel + bytesPerPixel + 3] = byte.MaxValue;
                            }
                            else
                            {
                                int parity = bits.Read(1);
                                int channel = channels - 1;
                                WaveletCoefficients alpha = ReadCoefficients(bits, WaveletAlpha, 9, 255);
                                WriteBlock(output, first, mipWidth * bytesPerPixel, bytesPerPixel, channel,
                                    prior[priorPixel + channel], alpha, parity);
                            }
                        }
                }
                previous[face] = output;
            }
            if (mip < fileSizes.Length && fileSizes[mip] != 0 &&
                headerSize + bits.ConsumedBytes(cursor) > fileSizes[mip])
                throw new InvalidDataException("IWI6 wavelet mip exceeds its declared file boundary.");
        }
        if (selected == 0 && headerSize + bits.ConsumedBytes(cursor) > fileLength)
            throw new InvalidDataException("IWI6 wavelet payload is truncated.");
        PixelEncoding encoding = format switch
        {
            6 or 7 => PixelEncoding.Bgra32,
            8 => PixelEncoding.LuminanceAlpha,
            9 => PixelEncoding.Luminance,
            10 => PixelEncoding.Alpha,
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
        MipLayout layout = CreateMipLayouts(outputWidth, outputHeight, 1, 1, encoding, shape)[0];
        byte[] encoded = new byte[layout.TotalEncodedByteCount];
        for (int face = 0; face < faceCount; face++)
            previous[face].CopyTo(encoded, face * layout.SurfaceEncodedByteCount);
        return CreateMipLevel(layout, DecodeSurfaces(encoded, layout, encoding), shape);
    }

    private readonly record struct WaveletCoefficients(int A, int B, int C)
    {
        public static WaveletCoefficients operator +(WaveletCoefficients first, WaveletCoefficients second) =>
            new(first.A + second.A, first.B + second.B, first.C + second.C);
    }

    private static WaveletCoefficients ReadCoefficients(WaveletBits bits, WaveletSymbol[] table, int bitCount, int bias) =>
        new(DecodeWaveletValue(bits, table, bitCount, bias), DecodeWaveletValue(bits, table, bitCount, bias),
            DecodeWaveletValue(bits, table, bitCount, bias));

    private static int DecodeWaveletValue(WaveletBits bits, WaveletSymbol[] table, int bitCount, int bias)
    {
        WaveletSymbol symbol = table[bits.Peek(12)];
        if (symbol.Bits == 0) throw new InvalidDataException("IWI6 wavelet Huffman code is invalid.");
        bits.Consume(symbol.Bits);
        return symbol.Value == short.MinValue ? bits.Read(bitCount) - bias : symbol.Value;
    }

    private static void WriteBlock(byte[] output, int first, int stride, int bytesPerPixel, int channel, int source,
        WaveletCoefficients coefficient, int parity)
    {
        int a = coefficient.A, b = coefficient.B, c = coefficient.C, baseValue = 2 * source;
        output[first + channel] = unchecked((byte)(parity + ((c + b + a + baseValue) >> 1)));
        output[first + channel + bytesPerPixel] = unchecked((byte)((a + baseValue - (c + b)) >> 1));
        output[first + channel + stride] = unchecked((byte)((b - c + baseValue - a) >> 1));
        output[first + channel + stride + bytesPerPixel] = unchecked((byte)((baseValue - a - (b - c)) >> 1));
    }

    private sealed class WaveletBits(byte[] data)
    {
        private int _start;
        private long _position;
        internal bool Started { get; private set; }

        internal void Start(int offset)
        {
            if (data.Length - offset < 2) throw new InvalidDataException("IWI6 wavelet bitstream is truncated.");
            _start = offset;
            Started = true;
        }

        internal int Peek(int count)
        {
            int byteIndex = _start + checked((int)(_position >> 3));
            uint packed = byteIndex < data.Length ? data[byteIndex] : 0u;
            if (byteIndex + 1 < data.Length) packed |= (uint)data[byteIndex + 1] << 8;
            if (byteIndex + 2 < data.Length) packed |= (uint)data[byteIndex + 2] << 16;
            return (int)((packed >> (int)(_position & 7)) & ((1u << count) - 1));
        }

        internal int Read(int count)
        {
            int value = Peek(count);
            Consume(count);
            return value;
        }

        internal void Consume(int count)
        {
            if (!Started || count < 1 || count > 16 || _position > (long)(data.Length - _start) * 8 - count)
                throw new InvalidDataException("IWI6 wavelet bitstream is truncated.");
            _position += count;
        }

        internal long ConsumedBytes(int rawCursor) => Started ? _start + ((_position + 7) >> 3) : rawCursor;
    }
}

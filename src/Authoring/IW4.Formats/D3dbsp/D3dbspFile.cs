using IW4.Formats.Codecs.D3dbsp;
using IW4.Game.Assets.ComWorld;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.Intrinsics.Arm;

namespace IW4.Formats.D3dbsp;

public sealed class D3dbspFile
{
    private const uint Ident = 0x50534249;
    private const uint Version = 22;
    private const int HeaderSize = 12;
    private const int ChunkDescriptorSize = 8;
    private const int MaximumChunkCount = 100;
    private static uint[]? _crcTable;

    private D3dbspFile(IReadOnlyList<D3dbspLump> lumps)
    {
        Lumps = lumps;
    }

    public IReadOnlyList<D3dbspLump> Lumps { get; }

    public ReadOnlySpan<byte> GetRequiredData(D3dbspLumpType type) =>
        Lumps.FirstOrDefault(lump => lump.Type == type)?.Data ??
        throw new InvalidDataException($"The d3dbsp has no {FormatType(type)} chunk.");

    public ReadOnlySpan<byte> GetOptionalData(D3dbspLumpType type) =>
        Lumps.FirstOrDefault(lump => lump.Type == type)?.Data ?? [];

    public bool HasLump(D3dbspLumpType type) =>
        Lumps.Any(lump => lump.Type == type);

    public IReadOnlyList<IReadOnlyDictionary<string, string>> GetEntities() =>
        D3dbspMapEntsCodec.DecodeEntities(GetRequiredData(D3dbspLumpType.Entities));

    public IReadOnlyList<string> GetStaticModelNames(IReadOnlySet<string>? staticScriptModelNames = null) =>
        D3dbspMapEntsCodec.DecodeStaticModelNames(
            GetRequiredData(D3dbspLumpType.Entities), staticScriptModelNames);

    public IReadOnlyList<(string Name, Matrix4x4 Transform)> GetRenderStaticModels()
    {
        var models = D3dbspMapEntsCodec.DecodeStaticModels(
            GetRequiredData(D3dbspLumpType.Entities), defaultSunPrimaryLightIndex: 0);
        return Array.AsReadOnly(models.Select(model =>
        {
            var axis = model.Axis;
            float scale = model.Scale;
            return (model.ModelName, new Matrix4x4(
                scale * axis[0].X, scale * axis[0].Y, scale * axis[0].Z, 0,
                scale * axis[1].X, scale * axis[1].Y, scale * axis[1].Z, 0,
                scale * axis[2].X, scale * axis[2].Y, scale * axis[2].Z, 0,
                model.Origin.X, model.Origin.Y, model.Origin.Z, 1));
        }).ToArray());
    }

    public IReadOnlyList<string> GetNamedEntityModelNames() =>
        D3dbspMapEntsCodec.DecodeNamedEntityModelNames(
            GetRequiredData(D3dbspLumpType.Entities));

    public IReadOnlyList<string> GetRenderMaterialNames() =>
        D3dbspGfxCodec.DecodeRenderMaterialNames(this);

    public IReadOnlyList<(string Material, byte LightmapIndex, byte PrimaryLightIndex, byte ReflectionProbeIndex, IReadOnlyList<(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector2 LightmapUv, Vector4 Color)> Vertices)>
        GetRenderTriangles() => D3dbspGfxCodec.DecodeRenderTriangles(this);

    public IReadOnlyList<IReadOnlyList<byte[]>?> GetRenderReflectionProbeRgbaMips() =>
        D3dbspImageCodec.DecodeRenderReflectionProbeRgbaMips(GetOptionalData(D3dbspLumpType.ReflectionProbes));

    public IReadOnlyList<(byte[] Primary, byte[] UpperRgba, byte[] LowerRgba)> GetRenderLightmapPlanes() =>
        D3dbspImageCodec.DecodeRenderLightmapPlanes(GetOptionalData(D3dbspLumpType.LightBytes));

    public IReadOnlyList<ComPrimaryLight> GetRenderPrimaryLights() =>
        D3dbspPrimaryLightCodec.Decode(GetOptionalData(D3dbspLumpType.PrimaryLights));

    public static D3dbspFile Create(
        IReadOnlyList<(D3dbspLumpType Type, byte[] Data)> lumps)
    {
        ArgumentNullException.ThrowIfNull(lumps);
        if (lumps.Count > MaximumChunkCount)
        {
            throw new ArgumentException(
                $"A version 22 d3dbsp cannot contain more than {MaximumChunkCount} chunks.",
                nameof(lumps));
        }

        var seenTypes = new HashSet<D3dbspLumpType>();
        var created = new D3dbspLump[lumps.Count];
        for (int index = 0; index < lumps.Count; index++)
        {
            (D3dbspLumpType type, byte[] data) = lumps[index];
            ArgumentNullException.ThrowIfNull(data);
            if (!seenTypes.Add(type))
            {
                throw new ArgumentException(
                    $"The d3dbsp contains duplicate {FormatType(type)} chunks.",
                    nameof(lumps));
            }

            var payload = data.ToArray();
            created[index] = new D3dbspLump(
                type,
                payload,
                new byte[GetPaddingLength(checked((uint)payload.Length))]);
        }

        return new D3dbspFile(Array.AsReadOnly(created));
    }

    public static D3dbspFile Read(string path) => ReadCore(path, calculateChecksum: false).File;

    public static (D3dbspFile File, uint Checksum) ReadWithChecksum(string path) =>
        ReadCore(path, calculateChecksum: true);

    private static (D3dbspFile File, uint Checksum) ReadCore(string path, bool calculateChecksum)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 1024 * 1024,
            FileOptions.SequentialScan);

        // The map CRC covers the original header, directory, payloads and padding in file order.
        uint crc = uint.MaxValue;
        void ReadPart(Span<byte> buffer, string description)
        {
            try
            {
                stream.ReadExactly(buffer);
            }
            catch (EndOfStreamException exception)
            {
                throw new InvalidDataException($"The d3dbsp ended while reading {description}.", exception);
            }
            if (calculateChecksum) crc = UpdateChecksum(crc, buffer);
        }

        Span<byte> header = stackalloc byte[HeaderSize];
        ReadPart(header, "header");

        uint ident = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (ident != Ident)
            throw new InvalidDataException("The file does not begin with the d3dbsp 'IBSP' identifier.");

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        if (version != Version)
            throw new InvalidDataException($"Unsupported d3dbsp version {version}. Expected version {Version}.");

        uint chunkCount = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        if (chunkCount > MaximumChunkCount)
        {
            throw new InvalidDataException(
                $"The d3dbsp declares {chunkCount} chunks; version 22 supports at most {MaximumChunkCount}.");
        }

        var descriptors = new (D3dbspLumpType Type, uint Length)[chunkCount];
        var seenTypes = new HashSet<D3dbspLumpType>();
        Span<byte> descriptor = stackalloc byte[ChunkDescriptorSize];
        for (int index = 0; index < descriptors.Length; index++)
        {
            ReadPart(descriptor, $"chunk descriptor {index}");
            var type = (D3dbspLumpType)BinaryPrimitives.ReadUInt32LittleEndian(descriptor);
            if (!seenTypes.Add(type))
            {
                throw new InvalidDataException(
                    $"The d3dbsp directory contains duplicate {FormatType(type)} chunks.");
            }

            descriptors[index] = (
                type,
                BinaryPrimitives.ReadUInt32LittleEndian(descriptor[4..]));
        }

        long declaredPayloadSize = 0;
        foreach ((D3dbspLumpType _, uint length) in descriptors)
            declaredPayloadSize = checked(declaredPayloadSize + length + GetPaddingLength(length));

        long remainingFileSize = stream.Length - stream.Position;
        if (declaredPayloadSize != remainingFileSize)
        {
            throw new InvalidDataException(
                $"The d3dbsp directory declares {declaredPayloadSize} payload bytes, but the file contains {remainingFileSize} bytes after the directory.");
        }

        var lumps = new D3dbspLump[descriptors.Length];
        for (int index = 0; index < descriptors.Length; index++)
        {
            (D3dbspLumpType type, uint length) = descriptors[index];
            if (length > int.MaxValue)
            {
                throw new InvalidDataException(
                    $"Chunk {index} ({FormatType(type)}) is too large for this process: {length} bytes.");
            }

            var data = new byte[(int)length];
            ReadPart(data, $"chunk {index} ({FormatType(type)}) payload");

            int paddingLength = GetPaddingLength(length);
            var padding = new byte[paddingLength];
            if (paddingLength != 0)
                ReadPart(padding, $"chunk {index} ({FormatType(type)}) padding");

            lumps[index] = new D3dbspLump(type, data, padding);
        }

        if (stream.Position != stream.Length)
        {
            throw new InvalidDataException(
                $"The d3dbsp has {stream.Length - stream.Position} trailing bytes after its declared chunks.");
        }

        return (new D3dbspFile(Array.AsReadOnly(lumps)), calculateChecksum ? ~crc : 0);
    }

    public void Write(string path) => Write(path, overwrite: false);

    public void Write(string path, bool overwrite)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Lumps.Count > MaximumChunkCount)
            throw new InvalidOperationException($"A version 22 d3dbsp cannot contain more than {MaximumChunkCount} chunks.");
        D3dbspOutputFile.Write(path, overwrite, WriteTo);
    }

    private void WriteTo(Stream stream)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Ident);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], Version);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], checked((uint)Lumps.Count));
        stream.Write(header);

        Span<byte> descriptor = stackalloc byte[ChunkDescriptorSize];
        foreach (D3dbspLump lump in Lumps)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(descriptor, (uint)lump.Type);
            BinaryPrimitives.WriteUInt32LittleEndian(descriptor[4..], lump.Length);
            stream.Write(descriptor);
        }

        foreach (D3dbspLump lump in Lumps)
        {
            stream.Write(lump.Data);
            stream.Write(lump.Padding);
        }
    }

    public long GetPayloadOffset(int index)
    {
        if ((uint)index >= (uint)Lumps.Count)
            throw new ArgumentOutOfRangeException(nameof(index));

        long offset = checked(HeaderSize + (long)ChunkDescriptorSize * Lumps.Count);
        for (int previous = 0; previous < index; previous++)
            offset = checked(offset + Lumps[previous].Length + Lumps[previous].Padding.Length);
        return offset;
    }

    private static int GetPaddingLength(uint length) => (int)((0u - length) & 3u);

    private static uint UpdateChecksum(uint crc, ReadOnlySpan<byte> buffer)
    {
        if (Crc32.Arm64.IsSupported)
        {
            while (buffer.Length >= sizeof(ulong))
            {
                crc = Crc32.Arm64.ComputeCrc32(crc, BinaryPrimitives.ReadUInt64LittleEndian(buffer));
                buffer = buffer[sizeof(ulong)..];
            }
            foreach (byte value in buffer) crc = Crc32.ComputeCrc32(crc, value);
            return crc;
        }

        uint[] table = LazyInitializer.EnsureInitialized(ref _crcTable, CreateCrcTable);
        foreach (byte value in buffer)
            crc = table[(int)((crc ^ value) & 0xff)] ^ (crc >> 8);
        return crc;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (int index = 0; index < table.Length; index++)
        {
            uint crc = (uint)index;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ (0xedb88320u & (uint)-(int)(crc & 1));
            table[index] = crc;
        }
        return table;
    }

    private static string FormatType(D3dbspLumpType type) =>
        Enum.IsDefined(type) ? type.ToString() : $"0x{(uint)type:X8}";
}

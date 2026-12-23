using System.Security.Cryptography;
using IW4.Game.Assets.Sound;

namespace IW4.Linker.Packaging;

/// <summary>
/// Collects unchanged streamed sound payloads for a named, headerless sound package.
/// </summary>
public sealed class SoundFilePackager
{
    private const int PayloadAlignment = 2048;

    private readonly MemoryStream _stream = new();
    private readonly Dictionary<string, List<(int Offset, int Length)>> _payloads = new(StringComparer.Ordinal);

    public int PayloadCount { get; private set; }

    public ReadOnlyMemory<byte> Bytes => _stream.GetBuffer().AsMemory(0, checked((int)_stream.Length));

    public StreamedSound AddPayload(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length == 0 || payload.Length > SoundFile.MaxInMemoryPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(payload), "A streamed sound payload must be nonempty and within the supported payload limit.");

        string hash = Convert.ToHexString(SHA256.HashData(payload));
        if (_payloads.TryGetValue(hash, out List<(int Offset, int Length)>? matches))
        {
            foreach ((int existingOffset, int length) in matches)
            {
                if (payload.AsSpan().SequenceEqual(_stream.GetBuffer().AsSpan(existingOffset, length)))
                    return CreateReference(existingOffset, length);
            }
        }

        long offset = PayloadCount == 0
            ? 0
            : (_stream.Length + PayloadAlignment - 1) / PayloadAlignment * PayloadAlignment;
        if (offset + payload.Length > int.MaxValue)
            throw new InvalidDataException("The sound package exceeds the signed 32-bit stream offset range.");

        _stream.SetLength(offset);
        _stream.Position = offset;
        _stream.Write(payload);
        if (matches is null)
            _payloads.Add(hash, new List<(int Offset, int Length)> { (checked((int)offset), payload.Length) });
        else
            matches.Add((checked((int)offset), payload.Length));
        PayloadCount++;
        return CreateReference(checked((int)offset), payload.Length);
    }

    public byte[] ToArray() => _stream.ToArray();

    private static StreamedSound CreateReference(int offset, int length) => new()
    {
        FileIndex = StreamedSound.NamedFileIndex,
        Source = new StreamedSoundFileSource
        {
            StreamFileOffset = offset,
            StreamFileLength = length
        }
    };
}

using System.Buffers.Binary;

namespace IW4.Game.Assets.TechniqueSet;

/// <summary>Big-endian PS3 load definition at shader root +0x04.</summary>
public readonly ref struct MaterialShaderProgram
{
    private readonly ReadOnlySpan<byte> _bytes;

    public MaterialShaderProgram(ReadOnlySpan<byte> bytes, MaterialShaderKind kind)
    {
        int size = MaterialShaderAsset.GetSerializedSize(kind) - sizeof(uint);
        if (bytes.Length != size)
            throw new ArgumentException($"A {kind} shader program occupies {size} bytes.", nameof(bytes));
        _bytes = bytes;
    }

    public MaterialShaderLoadDef LoadDef => new(
        BinaryPrimitives.ReadInt32BigEndian(_bytes),
        BinaryPrimitives.ReadUInt32BigEndian(_bytes[4..]));

    // The serialized pixel definition uses the first eight bytes. Its remaining
    // twelve bytes must survive linking, including when they contain nonzero data.
    // Native pixel program creation (PS3 0x361F38) reuses the 20 bytes for
    // the constant table address, command buffer byte offset, word count,
    // two 16-bit lengths (table halfwords and microcode bytes) and microcode address.
    public ReadOnlySpan<byte> LoadDefTail => _bytes[MaterialShaderAsset.ShaderLoadDefSerializedSize..];
}

public readonly record struct MaterialShaderLoadDef(int EncodedBytecodePointer, uint ByteCount);

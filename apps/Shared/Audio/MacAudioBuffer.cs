using System.Runtime.InteropServices;

namespace IW4.Desktop.Audio;

[StructLayout(LayoutKind.Sequential)]
internal struct MacAudioBuffer
{
    internal uint Channels, ByteCount;
    internal nint Data;
}

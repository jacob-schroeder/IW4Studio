using System.Runtime.InteropServices;

namespace IW4.Desktop.Audio;

// Core Audio's variable-length AudioBufferList with space for two planar channels.
[StructLayout(LayoutKind.Sequential)]
internal struct MacAudioBufferList
{
    internal uint Count;
    internal MacAudioBuffer First, Second;
}

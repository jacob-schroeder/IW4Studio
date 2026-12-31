using IW4.Game.Database;
using IW4.Linker.Packaging;
using IW4.Studio.Documents.Memory;

namespace IW4.Studio.Documents;

internal sealed record SavedFastFile(string Path, ReadOnlyMemory<byte> Digest, DbHeader Header,
    ZoneMemoryBreakdown Memory, FastFileFrameIndex? Frames);

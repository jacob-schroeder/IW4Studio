using IW4.Runtime.Database;

namespace IW4.Runtime.Strings;

internal sealed record ScriptStringTableState(
    ScriptStringTableEntry[] Entries,
    Dictionary<DbZoneHandle, ushort[]> HandlesByZone,
    ushort[] PersistentHandles,
    int NextHandle);

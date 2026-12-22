using IW4.Game.Pointers;
using IW4.Game.Zone;
using System.Text.Json.Serialization;

namespace IW4.Game.ScriptStrings;

public readonly record struct ScriptStringHandle(ushort Value)
{
    public static ScriptStringHandle Null => new(0);
    public bool IsNull => Value is 0;
    public override string ToString() => "0x" + Value.ToString("X4");
}

public sealed record XScriptStringEntry(int Index, int PointerSerializedOffset,
    XBlockAddress PointerCellAddress, XString Pointer, string? Value, ScriptStringHandle RuntimeHandle);

// Loading replaces the zone-local index with a global script-string handle. Keep the original index for relinking.
public sealed record ScriptStringReference(ushort RawLocalIndex, string? Text,
    ScriptStringHandle RuntimeHandle, XBlockAddress DestinationCellAddress)
{
    private readonly bool knownNull;

    public ScriptStringReference(XScriptStringEntry entry, XBlockAddress destination)
        : this(checked((ushort)entry.Index), entry.Value, entry.RuntimeHandle, destination)
        => knownNull = entry is { Value: null, Index: not 0 };

    [JsonIgnore]
    public bool HasResolvedValue => knownNull || RawLocalIndex == 0 || Text != null;
}

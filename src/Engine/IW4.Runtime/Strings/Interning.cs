using IW4.Game.ScriptStrings;
using IW4.Game.Zone;
using IW4.Runtime.Database;

namespace IW4.Runtime.Strings;

// Map serialized ushort indices to process-wide script-string handles for this zone.
public sealed class ZoneScriptStringTable
{
    private bool[] used = [];
    private IReadOnlyList<XScriptStringEntry>? entriesByIndex;
    public bool IsInitialized => entriesByIndex != null;
    public IReadOnlyList<XScriptStringEntry> Entries => entriesByIndex ?? [];
    public IEnumerable<string?> UnreferencedValues =>
        from entry in Entries where !used[entry.Index] select entry.Value;

    public void Initialize(IReadOnlyList<XScriptStringEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (IsInitialized)
            throw new InvalidOperationException("The XZone script-string table is already initialized.");

        var snapshot = entries.ToArray();
        for (var i = 0; i < snapshot.Length; ++i)
            if (snapshot[i].Index != i)
                throw new InvalidDataException($"XZone script-string entry {i} reports local index {snapshot[i].Index}.");

        used = new bool[snapshot.Length];
        entriesByIndex = Array.AsReadOnly(snapshot);
    }

    public ScriptStringReference Resolve(ushort rawLocalIndex, XBlockAddress destinationCellAddress, string memberName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(memberName);
        if (!IsInitialized)
            throw new InvalidOperationException($"Cannot resolve {memberName} before the XZone script-string table is initialized.");
        if (rawLocalIndex >= used.Length)
            throw new InvalidDataException($"{memberName} local script-string index 0x{rawLocalIndex:X4} is outside the XZone table of 0x{used.Length:X} entries.");

        used[rawLocalIndex] = true;
        return new(Entries[rawLocalIndex], destinationCellAddress);
    }
}

public sealed record ScriptStringTableEntry(ScriptStringHandle Handle, string Text, ScriptStringUser Users);

public sealed class ScriptStringTableTransaction : IDisposable
{
    private (ScriptStringTable Table, ScriptStringTableState State)? pending;
    private readonly object gate = new();

    internal ScriptStringTableTransaction(ScriptStringTable table, ScriptStringTableState state)
        => pending = (table, state);

    public void Commit() => Finish(true);
    public void Dispose() => Finish(false);

    private void Finish(bool commit)
    {
        lock (gate)
        {
            if (pending is not { } work) return;
            pending = null;
            if (commit) work.Table.CommitTransaction(this);
            else work.Table.RollbackTransaction(this, work.State);
        }
    }
}

// Handles are opaque, deterministic within this runtime, and shared across loaded zones.
public sealed class ScriptStringTable
{
    private readonly Dictionary<ushort, ScriptStringTableEntry> slots = [];
    private readonly Dictionary<string, ScriptStringTableEntry> texts = new(StringComparer.Ordinal);
    private readonly Dictionary<DbZoneHandle, HashSet<ushort>> claims = [];
    private readonly Dictionary<ushort, HashSet<DbZoneHandle>> owners = [];
    private readonly HashSet<ushort> permanent = [];
    private int next = 1;
    private ScriptStringTableTransaction? active;

    public IReadOnlyCollection<ScriptStringTableEntry> Entries => slots.Values;

    public bool TryResolve(ScriptStringHandle handle, out string? text)
    {
        text = slots.GetValueOrDefault(handle.Value)?.Text;
        return handle.IsNull || text != null;
    }

    public bool TryGetHandle(string text, out ScriptStringHandle handle)
    {
        ArgumentNullException.ThrowIfNull(text);
        handle = texts.GetValueOrDefault(text)?.Handle ?? default;
        return !handle.IsNull;
    }

    private ScriptStringTableEntry Store(ScriptStringTableEntry value) =>
        slots[value.Handle.Value] = texts[value.Text] = value;

    private ScriptStringTableEntry Acquire(string text, ScriptStringUser flags)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (texts.TryGetValue(text, out var old))
            return (old.Users & flags) == flags ? old : Store(old with { Users = old.Users | flags });

        if (next > ushort.MaxValue)
            throw new InvalidOperationException("The managed script-string table exhausted its 16-bit handle space.");
        return Store(new(new(checked((ushort)next++)), text, flags));
    }

    public ScriptStringTableEntry Intern(string text, ScriptStringUser user)
    {
        var item = Acquire(text, user);
        permanent.Add(item.Handle.Value);
        return item;
    }

    private static void Check(DbZoneHandle owner)
    {
        if (owner.IsNone) throw new ArgumentOutOfRangeException(nameof(owner));
    }

    private static void Register<K,V>(Dictionary<K, HashSet<V>> map, K key, V value) where K : notnull
    {
        if (!map.TryGetValue(key, out var set)) map[key] = set = [];
        set.Add(value);
    }

    public ScriptStringTableEntry Intern(string text, ScriptStringUser user, DbZoneHandle owner)
    {
        Check(owner);
        var item = Acquire(text, user);
        Register(claims, owner, item.Handle.Value);
        Register(owners, item.Handle.Value, owner);
        return item;
    }

    public IReadOnlyCollection<ScriptStringHandle> GetZoneClaims(DbZoneHandle owner)
    {
        Check(owner);
        return claims.TryGetValue(owner, out var ids)
            ? Array.AsReadOnly(ids.Select(id => new ScriptStringHandle(id)).ToArray())
            : Array.Empty<ScriptStringHandle>();
    }

    public void ReleaseZoneClaims(DbZoneHandle owner)
    {
        Check(owner);
        if (!claims.Remove(owner, out var ids)) return;
        foreach (var id in ids)
        {
            if (owners.TryGetValue(id, out var zones))
            {
                zones.Remove(owner);
                if (zones.Count != 0) continue;
                owners.Remove(id);
            }

            if (permanent.Contains(id) || !slots.TryGetValue(id, out var value)) continue;
            var users = value.Users & ~ScriptStringUser.XZone;
            if (users == ScriptStringUser.None)
            {
                texts.Remove(value.Text);
                slots.Remove(id);
            }
            else Store(value with { Users = users });
        }
    }

    internal ScriptStringTableState CaptureState() => new(
        new Dictionary<string, ScriptStringTableEntry>(texts, StringComparer.Ordinal),
        new Dictionary<ushort, ScriptStringTableEntry>(slots),
        claims.ToDictionary(pair => pair.Key, pair => new HashSet<ushort>(pair.Value)),
        owners.ToDictionary(pair => pair.Key, pair => new HashSet<DbZoneHandle>(pair.Value)),
        new HashSet<ushort>(permanent), next);

    internal void RestoreState(ScriptStringTableState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        slots.Clear();
        texts.Clear();
        claims.Clear();
        owners.Clear();
        permanent.Clear();
        foreach (var pair in state.EntriesByHandle) slots.Add(pair.Key, pair.Value);
        foreach (var pair in state.EntriesByText) texts.Add(pair.Key, pair.Value);
        foreach (var pair in state.HandlesByZone) claims.Add(pair.Key, new(pair.Value));
        foreach (var pair in state.ZonesByHandle) owners.Add(pair.Key, new(pair.Value));
        permanent.UnionWith(state.PersistentHandles);
        next = state.NextHandle;
    }

    public ScriptStringTableTransaction BeginTransaction()
    {
        if (active != null)
            throw new InvalidOperationException("The script-string table already has an active load transaction.");
        return active = new(this, CaptureState());
    }

    private void CheckTransaction(ScriptStringTableTransaction transaction)
    {
        if (transaction != active)
            throw new InvalidOperationException("Script-string transaction ownership is inconsistent.");
    }

    internal void CommitTransaction(ScriptStringTableTransaction transaction)
    {
        CheckTransaction(transaction);
        active = null;
    }

    internal void RollbackTransaction(ScriptStringTableTransaction transaction, ScriptStringTableState state)
    {
        CheckTransaction(transaction);
        try { RestoreState(state); }
        finally { active = null; }
    }
}

using IW4.Linker.Plans;

namespace IW4.Linker.Capture;

internal struct PointerRelocationCandidates
{
    // Most keys have one relocation; allocate a list only for later matches.
    private PointerRelocation? first;
    private List<PointerRelocation>? additional;

    public void Add(PointerRelocation value)
    {
        if (first is null) first = value;
        else (additional ??= new List<PointerRelocation>(1)).Add(value);
    }

    public readonly PointerRelocation Single(string path, string kind, HashSet<AllocationSymbol>? allowed = null)
    {
        PointerRelocation? selected = null;
        int count = 0;
        if (first is { } initial && IsAllowed(initial, allowed))
        {
            selected = initial;
            ++count;
        }
        if (additional is not null)
        {
            foreach (var item in additional)
            {
                if (!IsAllowed(item, allowed)) continue;
                selected = item;
                ++count;
            }
        }
        if (count == 1 && selected is { } result) return result;
        throw new InvalidDataException($"{path} has {count} {kind} candidates; exact occurrence identity is required.");
    }

    private static bool IsAllowed(PointerRelocation item, HashSet<AllocationSymbol>? allowed) =>
        allowed is null || (item.Source is { } source && allowed.Contains(source.Symbol));
}

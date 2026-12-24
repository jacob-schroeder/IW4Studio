using System.Reflection;
using IW4.Game.Assets;
using IW4.Game.Assets.Weapon;

namespace IW4.Studio.Documents;

internal static class WeaponProperties<T>
{
    internal static readonly Dictionary<string, PropertyInfo> All = typeof(T)
        .GetProperties(BindingFlags.Instance | BindingFlags.Public)
        .Where(property => property.CanRead && property.SetMethod?.IsPublic == true && property.GetIndexParameters().Length == 0)
        .ToDictionary(property => property.Name);

    internal static readonly PropertyInfo[] NonPointers = All.Values.Where(property => !IsPointer(property)).ToArray();

    internal static readonly (PropertyInfo Member, PropertyInfo? Target, bool Retain)[] Layout =
        All.Values.Select(Classify).ToArray();

    private static bool IsPointer(PropertyInfo property) =>
        property.Name.EndsWith("Pointer", StringComparison.Ordinal);

    private static (PropertyInfo, PropertyInfo?, bool) Classify(PropertyInfo member)
    {
        string name = member.Name;
        if (!IsPointer(member))
        {
            bool retain = name is nameof(WeaponDef.Offset) or nameof(WeaponTailFlags.ReservedPadding) ||
                typeof(T) == typeof(WeaponVariantDef) && name is (nameof(WeaponVariantDef.InternalName) or
                    nameof(WeaponVariantDef.Padding73) or nameof(WeaponVariantDef.AiVsAiAccuracyGraphKnotCount)
                    or nameof(WeaponVariantDef.AiVsPlayerAccuracyGraphKnotCount));
            return (member, null, retain);
        }

        // A sound's outer and inner pointers both describe the same text.
        string key = name.EndsWith("ValuePointer", StringComparison.Ordinal) ? name[..^12] : name[..^7];
        var target = All.GetValueOrDefault(key);
        if (name == nameof(WeaponVariantDef.DefinitionPointer) || target != null &&
            target.PropertyType != typeof(string) && !typeof(BaseAsset).IsAssignableFrom(target.PropertyType))
            target = null;
        return (member, target, true);
    }
}

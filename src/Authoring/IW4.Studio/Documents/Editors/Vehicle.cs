using IW4.Game.Assets;
using IW4.Game.Assets.Vehicle;
using IW4.Game.Zone;
using IW4.Linker.Contracts;

namespace IW4.Studio.Documents;

public sealed class VehicleDraft
{
    public static IReadOnlyList<VehicleField> Fields { get; } = VehicleField.CreateCatalog();
    private static readonly Dictionary<string, VehicleField> Catalog = Fields.ToDictionary(f => f.Path);
    private readonly VehicleDefAsset basis;
    private Dictionary<VehicleField, object?> changes = [];

    internal VehicleDraft(VehicleDefAsset source) => basis = source;
    public VehicleDraft Clone() => new(basis) { changes = new(changes) };

    private object? Native(VehicleField field) =>
        changes.TryGetValue(field, out var edit) ? edit : field.Read(basis);

    private static string? DisplayName(BaseAsset? asset) => asset?.SerializedAssetName?.TrimStart(',');

    public object? GetValue(VehicleField field)
    {
        var value = Native(field);
        if (field.Kind == VehicleFieldKind.Choice) return value?.ToString();
        if (field.Kind == VehicleFieldKind.Boolean) return value is int n && n != 0;
        if (field.Kind == VehicleFieldKind.AssetReference) return DisplayName(value as BaseAsset);
        return value;
    }

    public void SetValue(VehicleField field, object? value)
    {
        switch (field.Kind)
        {
            case VehicleFieldKind.Text or VehicleFieldKind.SoundAlias when value is null or string:
                if (value is null or "") value = field.Read(basis) as string == "" ? "" : null;
                break;
            case VehicleFieldKind.Boolean when value is bool enabled:
                value = !enabled ? 0 : field.Read(basis) is int n && n != 0 ? n : 1;
                break;
            case VehicleFieldKind.Choice when value is string token && field.Options.Contains(token):
                value = Enum.Parse(field.NativeType, token);
                break;
            case VehicleFieldKind.Integer when value is int:
            case VehicleFieldKind.Float when value is float:
                break;
            default:
                throw new ArgumentException($"Invalid value for {field.Label}.", nameof(value));
        }
        Update(field, value);
    }

    internal void SetReference(VehicleField field, BaseAsset? definition)
    {
        if (field.Kind != VehicleFieldKind.AssetReference || definition != null && field.ReferenceType != definition.SerializedAssetType)
            throw new ArgumentException($"Invalid reference for {field.Label}.", nameof(definition));
        AssetKey? id = definition == null ? null : AssetKey.FromDefinition(definition);
        Update(field, definition);
        if (field.Path is "Phys.PhysPreset" or "TurretWeapon")
        {
            var target = Catalog[field.Path + "Name"];
            if (id is null || !ValidName(Native(target) as string, id))
                Update(target, DisplayName(definition));
        }
    }

    private static bool ValidName(string? name, AssetKey? expected = null)
    {
        if (name == null) return false;
        try
        {
            var family = expected is { } key ? key.Family : CanonicalAssetFamily.FromSerializedType(XAssetType.Sound);
            var resolved = AssetKey.FromWireName(family, name);
            return expected is null || resolved == expected.Value;
        }
        catch (ArgumentException) { return false; }
    }

    private static bool Equivalent(object? a, object? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is float x && b is float y)
            return BitConverter.SingleToUInt32Bits(x) == BitConverter.SingleToUInt32Bits(y);
        if (a is BaseAsset first && b is BaseAsset second)
            return first.SerializedAssetType == second.SerializedAssetType &&
                ValidName(second.SerializedAssetName, AssetKey.FromDefinition(first));
        return Equals(a, b);
    }

    private void Update(VehicleField field, object? value)
    {
        if (Equivalent(field.Read(basis), value)) changes.Remove(field);
        else changes[field] = value;
    }

    public void ApplyEdits(VehicleDraft before, VehicleDraft after)
    {
        foreach (var f in Fields)
        {
            var replacement = after.Native(f);
            if (!Equivalent(before.Native(f), replacement)) Update(f, replacement);
        }
    }

    internal bool Matches(VehicleDraft other) => Fields.All(f => Equivalent(Native(f), other.Native(f)));

    internal VehicleDefAsset ToAsset()
    {
        VehicleDefAsset result = new();
        VehicleField.CopyValues(basis, result);
        var detached = new Dictionary<object, object>();
        foreach (var (field, value) in changes)
        {
            if (field.Group is not { } group)
            {
                field.Write(result, value);
                continue;
            }
            if (!detached.TryGetValue(group, out var part))
            {
                var from = group.GetValue(basis) ?? throw new InvalidDataException($"Vehicle.{group.Name} is missing.");
                part = Activator.CreateInstance(group.PropertyType) ??
                    throw new InvalidDataException($"Vehicle.{group.Name} cannot be copied.");
                VehicleField.CopyValues(from, part);
                group.SetValue(result, part);
                detached.Add(group, part);
            }
            field.Write(part, value);
        }
        return result;
    }

    internal IReadOnlyList<AssetValidationIssue> Validate()
    {
        List<AssetValidationIssue> errors = [];
        foreach (var (field, value) in changes)
        {
            string error;
            if (value is float num && !float.IsFinite(num)) error = "Enter a finite number.";
            else if (value is not string text) continue;
            else if (text.Contains('\0')) error = "Text cannot contain NUL.";
            else if (text.Any(c => c > 255)) error = "Text must be representable as Latin-1.";
            else if (field.Kind == VehicleFieldKind.SoundAlias && !ValidName(text)) error = "Enter a valid sound alias name.";
            else continue;
            errors.Add(new(field.Path, error, AssetValidationSeverity.Error));
        }
        return errors;
    }
}

internal sealed class VehicleAdapter : AssetAuthoringAdapter<VehicleDefAsset, VehicleDraft>
{
    public override XAssetType AssetType => XAssetType.Vehicle;
    public override VehicleDraft CreateDraft(VehicleDefAsset definition) => new(definition);
    public override VehicleDraft CloneDraft(VehicleDraft draft) => draft.Clone();
    public override bool SemanticallyEquals(VehicleDraft left, VehicleDraft right) => left.Matches(right);
    public override VehicleDefAsset CreateDefinition(VehicleDraft draft) => draft.ToAsset();
    public override IReadOnlyList<AssetValidationIssue> Validate(VehicleDraft draft) => draft.Validate();
}

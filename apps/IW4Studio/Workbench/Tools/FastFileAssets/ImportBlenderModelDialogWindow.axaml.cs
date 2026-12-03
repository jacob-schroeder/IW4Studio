using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using IW4.Formats.XModel;
using IW4.Game.Zone;
using IW4.Studio.Desktop.Editors.XModel;

namespace IW4.Studio.Desktop.Workbench.Tools.FastFileAssets;

internal sealed record BlenderMaterialDetails(string Name, string Maps);

public sealed partial class ImportBlenderModelDialogWindow : Window
{
    internal static async Task ShowImportAsync(
        Window owner,
        FastFileAssetsNavigatorViewModel navigator)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(navigator);
        CancellationToken cancellationToken = navigator.EditingSession.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();
        var picked = await BlenderModelImport.PickAsync(owner);
        if (picked is not { } import)
            return;
        cancellationToken.ThrowIfCancellationRequested();
        var dialog = new ImportBlenderModelDialogWindow(
            import.Document,
            import.Source,
            cancellationToken,
            name => navigator.ValidateNewAssetName(XAssetType.XModel, name),
            name => navigator.ImportGlbModelAsync(name, import.Document, import.Source));
        _ = await dialog.ShowDialog<bool>(owner);
    }

    private readonly Func<string, string?> _validateName;
    private readonly Func<string, Task> _import;
    private readonly CancellationTokenRegistration _cancellation;
    private readonly CancellationToken _sessionCancellation;
    private bool _isImporting;
    private bool _closed;

    public ImportBlenderModelDialogWindow()
        : this(new XModelExportDocument([], [], [], [], []), "model.glb", CancellationToken.None,
            _ => "Import is unavailable.", _ => Task.CompletedTask)
    {
    }

    internal ImportBlenderModelDialogWindow(
        XModelExportDocument document,
        string source,
        CancellationToken sessionCancellation,
        Func<string, string?> validateName,
        Func<string, Task> import)
    {
        ArgumentNullException.ThrowIfNull(document);
        _sessionCancellation = sessionCancellation;
        _validateName = validateName ?? throw new ArgumentNullException(nameof(validateName));
        _import = import ?? throw new ArgumentNullException(nameof(import));
        InitializeComponent();
        Icon = AppIcon.Create();
        SourceTextBlock.Text = Path.GetFileName(source);
        SummaryTextBlock.Text = string.Join(" - ",
            CountLabel(document.Objects.Count, "mesh", "meshes"),
            CountLabel(document.Vertices.Count, "vertex", "vertices"),
            CountLabel(document.Triangles.Count, "triangle", "triangles"),
            CountLabel(document.Bones.Count, "bone", "bones"));
        if (document.SourceAnimationCount > 0)
            SummaryTextBlock.Text += "\nThe XModel uses the bind pose. Animation clips in this file require separate XAnim assets.";
        NameTextBox.Text = Path.GetFileNameWithoutExtension(source);

        var blockers = document.Materials.Where(material => material.ImportMaterial is null)
                .Select(material => (material.Name,
                    Warning: "No GLB material facts were decoded; export this material from Blender again."))
            .Concat(document.Materials.Where(material => material.ImportMaterial is
                { AlphaMode: XModelImportAlphaMode.Mask } imported &&
                MathF.Abs(imported.AlphaCutoff - 0.5f) > 0.000001f)
                .Select(material => (material.Name,
                    Warning: "The bundled MASK character shader uses an alpha cutoff of 0.5. Set the Blender cutoff to 0.5 to import this material.")))
            .ToArray();
        string[] warnings = blockers.Concat(document.Materials.SelectMany(material =>
                (material.ImportMaterial?.Warnings ?? []).Select(warning =>
                    (material.Name, Warning: warning))))
            .GroupBy(item => item.Warning, StringComparer.Ordinal)
            .Select(group => group.Count() == 1
                ? $"{group.First().Name}: {group.Key}"
                : $"{group.Count():N0} materials: {group.Key}")
            .ToArray();
        int sourceImages = document.Materials.SelectMany(row => new[]
            {
                row.ImportMaterial?.BaseColorImage, row.ImportMaterial?.NormalImage,
                row.ImportMaterial?.MetallicRoughnessImage
            }).OfType<XModelImportImage>().Distinct(ReferenceEqualityComparer.Instance).Count();
        string header = $"{CountLabel(document.Materials.Count, "material", "materials")} - " +
            CountLabel(sourceImages, "source texture", "source textures");
        MaterialDetails.Header = warnings.Length > 0
            ? $"{header} - {CountLabel(warnings.Length, "note", "notes")}" : header;
        MaterialDetails.IsExpanded = blockers.Length > 0;
        WarningsTextBlock.IsVisible = warnings.Length > 0;
        WarningsTextBlock.Text = string.Join(Environment.NewLine, warnings);
        MaterialRows.ItemsSource = document.Materials.Select(material =>
            new BlenderMaterialDetails(material.Name, DescribeMaps(material.ImportMaterial))).ToArray();
        Opened += (_, _) => NameTextBox.Focus();
        Closing += (_, args) => args.Cancel = _isImporting && !sessionCancellation.IsCancellationRequested;
        _cancellation = sessionCancellation.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (_closed) return;
            _isImporting = false;
            Close(false);
        }));
        Closed += (_, _) =>
        {
            _closed = true;
            _cancellation.Dispose();
        };
        RefreshValidation();
    }

    private static string CountLabel(int count, string singular, string plural) =>
        $"{count:N0} {(count == 1 ? singular : plural)}";

    private static string DescribeMaps(XModelImportMaterial? material)
    {
        if (material is null) return "Material data unavailable";
        string color = material.BaseColorImage is null ? "Solid color" : "Color texture";
        string normal = material.NormalImage is null ? "Flat normal" : "Normal texture";
        string specular = material.HasMetallicRoughness
            ? $"IW4 specular from metallic {(material.MetallicFactor ?? 1f):G3} and roughness {(material.RoughnessFactor ?? 1f):G3}"
            : "Neutral specular";
        if (material.MetallicRoughnessImage is not null)
            specular += " × packed texture";
        return $"{color} - {normal} - {specular}";
    }

    private void NameTextBox_TextChanged(object? sender, TextChangedEventArgs e) =>
        RefreshValidation();

    private async void ImportButton_Click(object? sender, RoutedEventArgs e)
    {
        string name = NameTextBox.Text ?? string.Empty;
        if (_isImporting || ValidateName(name) is not null)
        {
            RefreshValidation();
            return;
        }
        _isImporting = true;
        NameTextBox.IsEnabled = false;
        CancelButton.IsEnabled = false;
        ImportButton.IsEnabled = false;
        ImportButton.Content = "Importing...";
        ValidationTextBlock.Text = string.Empty;
        try
        {
            await _import(name);
            _isImporting = false;
            if (!_closed) Close(true);
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
            _isImporting = false;
            if (!_closed) Close(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                   InvalidDataException or InvalidOperationException or NotSupportedException or
                   ArgumentException or FormatException or OverflowException or System.Text.Json.JsonException or KeyNotFoundException)
        {
            ValidationTextBlock.Text = exception.Message;
        }
        finally
        {
            _isImporting = false;
            if (!_closed)
            {
                NameTextBox.IsEnabled = true;
                CancelButton.IsEnabled = true;
                ImportButton.Content = "Import";
                RefreshImportButton();
            }
        }
    }

    private void CancelButton_Click(object? sender, RoutedEventArgs e) => Close(false);

    private void RefreshValidation()
    {
        if (ValidationTextBlock is null || ImportButton is null)
            return;
        ValidationTextBlock.Text = ValidateName(NameTextBox.Text ?? string.Empty) ?? string.Empty;
        RefreshImportButton();
    }

    private void RefreshImportButton() => ImportButton.IsEnabled =
        !_isImporting && ValidateName(NameTextBox.Text ?? string.Empty) is null;

    private string? ValidateName(string name)
    {
        if (_sessionCancellation.IsCancellationRequested)
            return "The fastfile editing session has closed.";
        try
        {
            return _validateName(name);
        }
        catch (ObjectDisposedException)
        {
            return "The fastfile editing session has closed.";
        }
    }
}

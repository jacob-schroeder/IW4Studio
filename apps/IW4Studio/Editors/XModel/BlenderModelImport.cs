using Avalonia.Controls;
using Avalonia.Platform.Storage;
using IW4.Formats.XModel;
using IW4.Studio.Documents;

namespace IW4.Studio.Desktop.Editors.XModel;

internal static class BlenderModelImport
{
    internal static async Task<(XModelExportDocument Document, string Source)?> PickAsync(Window owner)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import a Blender model",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Binary glTF model (.glb)")
            {
                Patterns = ["*.glb", "*.GLB"], MimeTypes = ["model/gltf-binary"]
            }]
        });
        using IStorageFile? file = files.FirstOrDefault();
        if (file is null) return null;
        await using Stream stream = await file.OpenReadAsync();
        XModelExportDocument document = await Task.Run(() =>
        {
            if (!XModelGlbReader.TryReadNewModel(stream, XModelImportImageDecoder.Decode,
                    out XModelExportDocument? result, out var blockers) || result is null)
                throw new InvalidDataException(string.Join(Environment.NewLine, blockers));
            return result;
        });
        return (document, file.TryGetLocalPath() ?? file.Name);
    }

    internal static Task<(XModelDraft Draft, XModelAssemblyCompileResult Compiled)> PrepareAsync(
        string name, XModelExportDocument document, string source) => Task.Run(() =>
    {
        var draft = XModelDraft.FromGlb(name, document, source, Path.Combine(AppContext.BaseDirectory, "bootstrap", "ps3"));
        return (draft, XModelAssemblyCompiler.Compile(draft));
    });
}

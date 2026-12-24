namespace IW4.Studio.Desktop.Persistence;

internal static class StudioLocalData
{
    internal static string GetDirectory(string name)
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(root))
            throw new IOException("The per-user application data folder is unavailable.");
        return Path.Combine(root, "IW4Studio", name);
    }
}

namespace Mochi.Frontend.Services;

public static class MochiPaths
{
    public static string DataDirectory
    {
        get
        {
            var overrideDirectory = Environment.GetEnvironmentVariable("MOCHI_DATA_DIR");
            return !string.IsNullOrWhiteSpace(overrideDirectory)
                ? Path.GetFullPath(overrideDirectory)
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mochi");
        }
    }

    public static string WorkbenchFile
    {
        get
        {
            var overridePath = Environment.GetEnvironmentVariable("MOCHI_DATA_PATH");
            return !string.IsNullOrWhiteSpace(overridePath)
                ? overridePath
                : Path.Combine(DataDirectory, "workbench.json");
        }
    }
}

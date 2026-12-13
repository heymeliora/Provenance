namespace Provenance.Common;

public static class AppPaths
{
    private static string _dataDirectoryName = "Provenance";
    private static string? _logsOverride;
    private static string? _programDataOverride;
    private static string? _runtimeFolderOverride;

    /// <summary>The directory name used for app-specific user and machine data.</summary>
    public static string DataDirectoryName => Volatile.Read(ref _dataDirectoryName);

    public static void SetDataDirectoryName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\'))
            throw new ArgumentException("The app data directory name must be a single valid folder name.", nameof(name));
        Volatile.Write(ref _dataDirectoryName, name);
    }

    public static string? UserData =>
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) is { Length: > 0 } root
            ? Path.Combine(root, DataDirectoryName) : null;

    public const string LogsFolder = "logs";

    public static string Logs => Volatile.Read(ref _logsOverride) ?? Path.Combine(ProgramData, LogsFolder);

    public static void SetLogsFolder(string? folder) => Volatile.Write(ref _logsOverride, folder);

    public static string ProgramData => Volatile.Read(ref _programDataOverride)
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), DataDirectoryName);

    public static void SetProgramDataFolder(string? folder) => Volatile.Write(ref _programDataOverride, folder);

    /// <summary>Overrides runtime data storage for app variants that use per-user data instead of ProgramData.</summary>
    public static void SetRuntimeFolder(string? folder) => Volatile.Write(ref _runtimeFolderOverride,
        folder is null ? null : Path.GetFullPath(folder));

    /// <summary>The app's runtime data root. Defaults to the protected machine-wide root for the WPF app.</summary>
    public static string RuntimeFolder => Volatile.Read(ref _runtimeFolderOverride) ?? ProgramData;

    public static string RuntimePath(string name)
    {
        if (Volatile.Read(ref _runtimeFolderOverride) is null)
            return Provenance.Common.Security.ProtectedFolders.PathFor(name);
        var ipc = Path.Combine(RuntimeFolder, "ipc");
        Directory.CreateDirectory(ipc);
        return Path.Combine(ipc, name);
    }

    public static string RuntimeSubDir(string name)
    {
        if (Volatile.Read(ref _runtimeFolderOverride) is null)
            return Provenance.Common.Security.ProtectedFolders.SubDir(name);
        var dir = Path.Combine(RuntimeFolder, "ipc", name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string RuntimeRootSubDir(string name, bool usersMayRead = false)
    {
        if (Volatile.Read(ref _runtimeFolderOverride) is null)
            return Provenance.Common.Security.ProtectedFolders.RootSubDir(name, usersMayRead);
        var dir = Path.Combine(RuntimeFolder, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string Windows => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    public static string SystemX86 => Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
    public static string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    public static string ProgramFilesX86 => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    public static string CommonAppData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    public static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    public static string UserProfile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string ExplorerExe => Path.Combine(Windows, "explorer.exe");

    public static string Special(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);
}

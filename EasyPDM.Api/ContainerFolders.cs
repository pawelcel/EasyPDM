// In a container, what is outside every mounted volume is deleted together with the container, that
// is at the next update. The file storage must not be there unnoticed.
static class ContainerFolders
{
    // DOTNET_RUNNING_IN_CONTAINER is set by the .NET images EasyPDM's own is built on.
    public static bool IsLostOnUpdate(string path)
    {
        if (Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") != "true")
            return false;
        try { return IsLostOnUpdate(path, File.ReadAllLines("/proc/self/mountinfo")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // The mount point is the fifth field; a space in it is written as \040.
    internal static bool IsLostOnUpdate(string path, IEnumerable<string> mountInfo) =>
        !mountInfo.Select(line => line.Split(' '))
            .Where(fields => fields.Length > 4 && fields[4] != "/")
            .Any(fields => StoragePaths.IsUnder(path, fields[4].Replace("\\040", " ")) || path == fields[4].Replace("\\040", " "));
}

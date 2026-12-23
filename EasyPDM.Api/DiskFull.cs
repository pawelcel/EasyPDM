// No room left on a disk of the server: its temporary folder, where uploads and backups are put
// together, or the disk of the database. Answered with 507 and what it is (Program.cs); it used to
// be an error without a word. A full file storage is StorageUnavailableException.
static class DiskFull
{
    public const string Message = "The server's disk is full. Nothing was saved.";
    public const string DatabaseMessage = "The disk of the database is full. The change was not saved.";

    // ENOSPC and EDQUOT; ERROR_HANDLE_DISK_FULL and ERROR_DISK_FULL on Windows.
    public static bool Is(Exception e) =>
        e is IOException && (OperatingSystem.IsWindows() ? (e.HResult & 0xFFFF) is 39 or 112 : e.HResult is 28 or 122)
        || e.InnerException is { } inner && Is(inner);
}

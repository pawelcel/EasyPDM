// Pliki tymczasowe na duże odpowiedzi (kopia zapasowa, ZIP dokumentacji). Wcześniej archiwa
// powstawały w pamięci albo były czytane do byte[] przed wysłaniem: magazyn większy niż
// ~2 GB przekraczał limit tablicy, a mniejszy i tak zajmował tyle RAM-u, ile ważył. Teraz
// archiwum leży w katalogu tymczasowym i jest wysyłane strumieniem prosto z dysku.
static class TempFiles
{
    public static string NewPath(string prefix, string extension) =>
        Path.Combine(Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}{extension}");

    // Strumień do odczytu, który usuwa plik przy zamknięciu. Results.File zamyka strumień po
    // wysłaniu odpowiedzi (także przy zerwanym połączeniu), więc plik nie zostaje na dysku.
    public static FileStream OpenDeleteOnClose(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            bufferSize: 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);

    // What a program that was stopped in the middle left behind: backups and restores being made,
    // and uploads the web server keeps on the disk while it receives them (ASPNETCORE_*.tmp).
    public static void DeleteAbandoned(string directory, TimeSpan olderThan)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true };
        foreach (var pattern in (string[])["pdm_restore_*", "pdm_backup_*", "pdm_docs_*", "ASPNETCORE_*.tmp"])
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos(pattern, options).ToList())
                try
                {
                    if (DateTime.UtcNow - entry.LastWriteTimeUtc < olderThan)
                        continue;
                    if (entry is DirectoryInfo dir)
                        dir.Delete(recursive: true);
                    else
                        entry.Delete();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

using Npgsql;

// Ścieżki plików w bazie są bezwzględne (items.file_path itd.), więc każda operacja, po której
// magazyn plików leży gdzie indziej niż w chwili zapisu ścieżek, musi je przepisać: przeniesienie
// magazynu w Ustawieniach i przywrócenie kopii zapasowej na serwerze z innym katalogiem
// magazynu (inny komputer, Docker zamiast instalacji natywnej, Windows zamiast Linuksa).
public static class StoragePaths
{
    // Wszystkie tabele trzymające ścieżkę pliku w magazynie. Każda ma id UUID i file_path TEXT.
    // Lista jest jedna dla przenoszenia i przywracania -- wcześniej przenoszenie miało własną,
    // bez załączników projektu i weryfikacji klienta, przez co te pliki po przeniesieniu
    // magazynu przestawały się pobierać. items_all, nie widok items: pliki elementów w koszu
    // przenoszą się razem z resztą, inaczej po przywróceniu z kosza by się nie pobierały.
    public static readonly string[] FileTables =
        ["items_all", "item_attachments", "client_nodes", "project_attachments", "item_client_verification_attachments",
         "item_problem_attachments", "item_file_versions", "item_candidate_files"];

    // Nowe położenie pliku zapisanego pod storedPath, gdy magazyn jest teraz w newRoot.
    //
    // Gdy znany jest dawny katalog magazynu (oldRoot), wystarczy podmienić początek ścieżki --
    // ale tylko na granicy katalogu, żeby "/srv/storage" nie dopasowało "/srv/storage2/...".
    // Kopie zapasowe sprzed zapisywania katalogu magazynu go nie mają; wtedy szukamy pliku w
    // nowym magazynie po coraz krótszych końcówkach ścieżki (od najdłuższej, czyli najbardziej
    // jednoznacznej). Pliki w magazynie mają w nazwach identyfikatory, więc końcówka
    // "<projekt>/<element>.ext" nie trafi w cudzy plik.
    //
    // Ścieżki mogą pochodzić z innego systemu, dlatego dzielone są po obu separatorach.
    // Zwraca null, gdy pliku nie da się znaleźć -- wtedy wiersz zostaje bez zmian.
    public static string? Relocate(string storedPath, string? oldRoot, string newRoot, Func<string, bool> fileExists)
    {
        // Already here: rewriting is done again when an interrupted restore is finished, and the old
        // directory may be a parent of the new one.
        if (IsUnder(storedPath, newRoot) && fileExists(storedPath))
            return storedPath;

        if (oldRoot is not null)
        {
            var root = oldRoot.TrimEnd('/', '\\');
            if (storedPath.Length > root.Length
                && storedPath.StartsWith(root, StringComparison.Ordinal)
                && storedPath[root.Length] is '/' or '\\')
                return Here(Segments(storedPath[root.Length..]));
        }

        var segments = Segments(storedPath);
        for (var take = segments.Length - 1; take >= 1; take--)
        {
            var candidate = Here(segments[^take..]);
            if (fileExists(candidate))
                return candidate;
        }
        return null;

        // Before 26.12.28 a file could be stored under an ending that Windows does not take; there it
        // was unpacked from the backup under another name.
        string Here(string[] names)
        {
            var path = Path.Combine([newRoot, .. names]);
            var unpacked = Path.Combine([newRoot, .. names.Select(FilenameSanitizing.AsUnpackedOnWindows)]);
            return !fileExists(path) && fileExists(unpacked) ? unpacked : path;
        }
    }

    // Przepisuje ścieżki we wszystkich tabelach z FileTables. Zwraca liczbę zmienionych wierszy
    // i tych, których pliku nie ma: przepisanych, gdy wiadomo, gdzie powinien leżeć, inaczej
    // nietkniętych.
    public static async Task<(int Rewritten, int Missing)> RelocateAllAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string? oldRoot, string newRoot, Func<string, bool> fileExists)
    {
        var rewritten = 0;
        var missing = 0;
        foreach (var table in FileTables)
        {
            // Tabela może nie istnieć w bazie odtworzonej ze starej kopii, jeśli migracje jeszcze
            // jej nie dodały -- wtedy nie ma w niej czego przepisywać.
            await using (var exists = new NpgsqlCommand("SELECT to_regclass(@table) IS NOT NULL;", conn, tx))
            {
                exists.Parameters.AddWithValue("table", table);
                if (await exists.ExecuteScalarAsync() is not true)
                    continue;
            }

            var rows = new List<(Guid Id, string Path)>();
            // "table" pochodzi wyłącznie z FileTables (stałe w kodzie), więc interpolacja jest bezpieczna.
            await using (var select = new NpgsqlCommand($"SELECT id, file_path FROM {table} WHERE file_path IS NOT NULL;", conn, tx))
            await using (var reader = await select.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                    rows.Add((reader.GetGuid(0), reader.GetString(1)));
            }

            foreach (var (id, storedPath) in rows)
            {
                var relocated = Relocate(storedPath, oldRoot, newRoot, fileExists);
                if (relocated is null)
                {
                    missing++;
                    continue;
                }
                // Where it belongs is known from the old root alone; whether it is there is not.
                if (!fileExists(relocated))
                    missing++;
                if (relocated == storedPath)
                    continue;

                await using var update = new NpgsqlCommand($"UPDATE {table} SET file_path = @path WHERE id = @id;", conn, tx);
                update.Parameters.AddWithValue("path", relocated);
                update.Parameters.AddWithValue("id", id);
                await update.ExecuteNonQueryAsync();
                rewritten++;
            }
        }
        return (rewritten, missing);
    }

    // Every file the database names.
    public static async Task<List<string>> AllAsync(NpgsqlConnection conn)
    {
        var paths = new List<string>();
        await using var cmd = new NpgsqlCommand(
            string.Join(" UNION ", FileTables.Select(table => $"SELECT file_path FROM {table} WHERE file_path IS NOT NULL")) + ";", conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            paths.Add(reader.GetString(0));
        return paths;
    }

    // Whether anything in the database has this file, letter case aside: a storage on Windows or on
    // a network share does not tell it apart.
    public static async Task<bool> IsNamedAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string path)
    {
        await using var cmd = new NpgsqlCommand("SELECT " + string.Join(" OR ", FileTables.Select(table =>
            $"EXISTS (SELECT 1 FROM {table} WHERE fold_case(file_path) = fold_case(@path))")) + ";", conn, tx);
        cmd.Parameters.AddWithValue("path", path);
        return await cmd.ExecuteScalarAsync() is true;
    }

    // The path of an existing file under `root` with every name as the disk has it, or null.
    public static string? AsOnDisk(string root, string path)
    {
        var current = root;
        var segments = Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar);
        for (var i = 0; i < segments.Length; i++)
        {
            var directory = new DirectoryInfo(current);
            if (!directory.Exists)
                return null;
            var names = (i == segments.Length - 1 ? directory.EnumerateFiles() : directory.EnumerateDirectories().Cast<FileSystemInfo>())
                .Select(entry => entry.Name)
                .Where(name => string.Equals(name, segments[i], StringComparison.OrdinalIgnoreCase)).ToList();
            // Two names that differ only in case (Linux): the one that was asked for, or none.
            var match = names.Contains(segments[i]) ? segments[i] : OperatingSystem.IsWindows() ? names.FirstOrDefault() : null;
            if (match is null)
                return null;
            current = Path.Combine(current, match);
        }
        return current;
    }

    private static string[] Segments(string path) =>
        path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);

    internal static bool IsUnder(string path, string root)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(fullRoot, StringComparison.Ordinal);
    }
}

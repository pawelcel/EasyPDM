using Npgsql;

// Tło sprawdzające co minutę, czy nadszedł czas na automatyczną kopię zapasową wg
// harmonogramu w tabeli backup_schedule (Ustawienia -> Magazyn plików -> Automatyczna
// kopia). Kopia trafia do osobnego katalogu (BackupRoot) jako ZIP — ta sama zawartość
// co ręczne GET /api/settings/backup, tylko zapisana na dysku zamiast wysłana do
// przeglądarki. Stare automatyczne kopie ponad limit (schedule.RetentionCount, ustawiany
// w Ustawieniach) są kasowane, żeby katalog nie rósł bez końca.
class ScheduledBackupService(
    string connectionString, StorageSettings storage, string backupRoot, ILogger logger)
{
    // Backup nie próbuje się TYLKO w dokładnie zaplanowanej minucie — jeśli ta jedna próba
    // zawiedzie (np. chwilowy brak miejsca na dysku), bez retry kopia zostałaby całkowicie
    // pominięta na resztę dnia (kolejna szansa dopiero jutro, bez żadnego powiadomienia poza
    // logiem błędu). Ponawiamy więc co RetryInterval, aż do sukcesu albo końca dnia.
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(15);
    private DateTime? _lastFailedAttemptAt;

    // Uruchamiane ręcznie z Program.cs (nie przez DI/IHostedService — "app" jest tam budowane
    // przed rejestracją jakichkolwiek usług), z tokenem powiązanym z zamykaniem aplikacji
    // (app.Lifetime.ApplicationStopping).
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CheckAndRunAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Automatic backup: unexpected error while checking the schedule.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private async Task CheckAndRunAsync(CancellationToken stoppingToken)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(stoppingToken);

        var schedule = await SettingsEndpoints.GetBackupScheduleAsync(conn);
        if (!schedule.Enabled)
            return;

        var now = DateTime.Now;

        // LastRunAt wraca z Npgsql jako DateTime o Kind=Utc (kolumna last_run_at jest
        // TIMESTAMPTZ) — porównanie ".Date" wprost z "now" (Kind=Local) byłoby błędne w
        // strefach czasowych innych niż UTC: blisko północy (np. harmonogram na 00:15 w
        // Polsce, UTC+1/+2) obie daty kalendarzowe różniłyby się, zabezpieczenie "już dziś
        // była kopia" nigdy by się nie włączało, a usługa odpalałaby kopię ponownie co
        // minutę, dopóki czas lokalny nie doszedłby do przesunięcia strefy. ToLocalTime()
        // sprowadza obie strony porównania do tej samej, lokalnej doby.
        var lastRunLocal = schedule.LastRunAt?.ToLocalTime();

        // Niezależnie od częstotliwości: nie uruchamiaj drugi raz tego samego dnia (jedno
        // uruchomienie dziennie to i tak najczęstszy dopuszczalny wybór — "codziennie").
        if (lastRunLocal is not null && lastRunLocal.Value.Date == now.Date)
            return;

        // Od zaplanowanej minuty AŻ DO KOŃCA DNIA (nie tylko dokładnie w niej) — dzięki temu
        // jednorazowy błąd w catch niżej nie pomija całego dnia, tylko czeka na retry.
        var scheduledTimeToday = now.Date.AddHours(schedule.Hour).AddMinutes(schedule.Minute);
        if (now < scheduledTimeToday)
            return;
        if (_lastFailedAttemptAt is not null && now - _lastFailedAttemptAt.Value < RetryInterval)
            return;

        var dueToday = schedule.Frequency switch
        {
            "daily" => true,
            "weekly" => (int)now.DayOfWeek == schedule.DayOfWeek,
            "monthly" => now.Day == Math.Min(schedule.DayOfMonth ?? 1, DateTime.DaysInMonth(now.Year, now.Month)),
            _ => false
        };
        if (!dueToday)
            return;

        logger.LogInformation("Automatyczna kopia zapasowa: uruchamiam ({Frequency}).", schedule.Frequency);
        try
        {
            Directory.CreateDirectory(backupRoot);
            var fileName = $"pdm-auto-backup-{now:yyyy-MM-dd_HHmm}.zip";
            // Najpierw pod nazwą roboczą, potem przemianowanie: przerwana kopia nie zostaje pod
            // nazwą pasującą do pdm-auto-backup-*.zip, więc nie udaje gotowej i nie wypycha przy
            // przycinaniu starszej, prawdziwej kopii.
            var finalPath = Path.Combine(backupRoot, fileName);
            var partialPath = finalPath + ".partial";
            List<string> missing;
            try
            {
                missing = await SettingsEndpoints.CreateBackupZipAsync(connectionString, storage, partialPath);
                if (missing.Count > 0)
                    logger.LogWarning("Automatic backup: {Count} file(s) named by the database are not in the storage; they are listed in {Entry} in the backup.",
                        missing.Count, SettingsEndpoints.MissingFilesEntry);
                File.Move(partialPath, finalPath, overwrite: true);
            }
            catch
            {
                TempFiles.TryDelete(partialPath);
                throw;
            }

            PruneOldBackups(schedule.RetentionCount);

            const string sql = "UPDATE backup_schedule SET last_run_at = @now WHERE id = true;";
            await using var cmd = new NpgsqlCommand(sql, conn);
            // "now" jest Kind=Local (DateTime.Now, linia wyżej) — last_run_at to TIMESTAMPTZ,
            // więc zapis wymaga jawnego ToUniversalTime() (symetrycznie do odczytu, który
            // celowo robi ToLocalTime() na linii 63). Bez tego zapis albo rzuca wyjątkiem, albo
            // zapisuje przesunięty w czasie znacznik — w obu przypadkach strażnik "już dziś była
            // kopia" nigdy by się poprawnie nie włączył, a usługa próbowałaby ponownie co
            // RetryInterval bez końca.
            cmd.Parameters.AddWithValue("now", now.ToUniversalTime());
            await cmd.ExecuteNonQueryAsync(stoppingToken);

            _lastFailedAttemptAt = null;
            logger.LogInformation("Automatyczna kopia zapasowa: zapisano {FileName}.", fileName);
            await NotifyIncompleteAsync(conn, missing, fileName);
        }
        catch (Exception ex)
        {
            _lastFailedAttemptAt = now;
            logger.LogError(ex,
                "Automatic backup: it failed — retrying in {Minutes} min " +
                "(unless the day changes).", RetryInterval.TotalMinutes);
            await NotifyFailedAsync(ex, now);
        }
    }

    // Told once a day, with the first failure: the retries that follow are not news, and waiting
    // for the last of them would leave out a backup planned shortly before midnight.
    private DateTime? _reportedFailureOn;

    private async Task NotifyFailedAsync(Exception failure, DateTime now)
    {
        if (_reportedFailureOn == now.Date)
            return;
        try
        {
            // A connection of its own: the one of the attempt may be what broke. With the database
            // out of reach there is nowhere to put a notification, and the log has it.
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            var error = failure.Message.Trim();
            if (error.Length > 300)
                error = error[..300] + "…";
            foreach (var adminId in await Notifications.AdminIdsAsync(conn))
                await Notifications.NotifyAsync(conn, logger, adminId, "backup_failed", new { error });
            _reportedFailureOn = now.Date;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Automatic backup: administrators could not be told that it failed.");
        }
    }

    // The missing files administrators have been told about, so that a file lost for good is not
    // reported again with every backup. Kept in memory: after a restart they are told once more.
    private HashSet<string> _reportedMissing = [];

    private async Task NotifyIncompleteAsync(NpgsqlConnection conn, List<string> missing, string fileName)
    {
        var news = missing.Any(path => !_reportedMissing.Contains(path));
        _reportedMissing = [.. missing];   // one that is back and goes missing again is news again
        if (!news)
            return;
        foreach (var adminId in await Notifications.AdminIdsAsync(conn))
            await Notifications.NotifyAsync(conn, logger, adminId, "backup_incomplete", new { count = missing.Count, fileName });
    }

    private void PruneOldBackups(int retentionCount)
    {
        if (!Directory.Exists(backupRoot))
            return;

        var files = Directory.GetFiles(backupRoot, "pdm-auto-backup-*.zip")
            .OrderByDescending(f => f)
            .Skip(retentionCount);

        foreach (var file in files)
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }
}

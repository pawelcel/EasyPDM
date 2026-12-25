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
    // pominięta. Ponawiamy więc co RetryInterval, aż do sukcesu.
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(15);
    private long? _lastFailedAttemptAt;   // Environment.TickCount64: a clock put back does not put off the next attempt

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

        if (!IsDue(schedule, lastRunLocal, now))
            return;
        if (_lastFailedAttemptAt is { } failedAt && Environment.TickCount64 - failedAt < RetryInterval.TotalMilliseconds)
            return;

        logger.LogInformation("Automatyczna kopia zapasowa: uruchamiam ({Frequency}).", schedule.Frequency);
        try
        {
            Directory.CreateDirectory(backupRoot);
            var fileName = FormattableString.Invariant($"pdm-auto-backup-{now:yyyy-MM-dd_HHmm}.zip");
            // Najpierw pod nazwą roboczą, potem przemianowanie: przerwana kopia nie zostaje pod
            // nazwą pasującą do pdm-auto-backup-*.zip, więc nie udaje gotowej i nie wypycha przy
            // przycinaniu starszej, prawdziwej kopii.
            var finalPath = Path.Combine(backupRoot, fileName);
            var partialPath = finalPath + ".partial";
            BackupGaps gaps;
            try
            {
                gaps = await SettingsEndpoints.CreateBackupZipAsync(connectionString, storage, partialPath);
                gaps.Log(logger, "Automatic backup");
                File.Move(partialPath, finalPath, overwrite: true);
            }
            catch
            {
                TempFiles.TryDelete(partialPath);
                throw;
            }

            PruneOldBackups(backupRoot, schedule.RetentionCount, fileName, now);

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
            await NotifyIncompleteAsync(conn, gaps, fileName);
        }
        catch (Exception ex)
        {
            _lastFailedAttemptAt = Environment.TickCount64;
            logger.LogError(ex,
                "Automatic backup: it failed — retrying in {Minutes} min.", RetryInterval.TotalMinutes);
            await NotifyFailedAsync(ex, now);
        }
    }

    // The last moment the schedule named, up to now. A day the month does not have is its last day.
    internal static DateTime LastPlanned(BackupSchedule schedule, DateTime now)
    {
        var time = new TimeSpan(schedule.Hour, schedule.Minute, 0);
        DateTime InMonth(DateTime month) => new DateTime(month.Year, month.Month,
            Math.Min(schedule.DayOfMonth ?? 1, DateTime.DaysInMonth(month.Year, month.Month))) + time;
        switch (schedule.Frequency)
        {
            case "weekly":
                var day = now.Date.AddDays(-(((int)now.DayOfWeek - (schedule.DayOfWeek ?? 0) + 7) % 7)) + time;
                return day <= now ? day : day.AddDays(-7);
            case "monthly":
                var firstOfMonth = new DateTime(now.Year, now.Month, 1);
                return InMonth(firstOfMonth) is var planned && planned <= now ? planned : InMonth(firstOfMonth.AddMonths(-1));
            default:
                return now.Date + time <= now ? now.Date + time : now.Date.AddDays(-1) + time;
        }
    }

    // Due when no backup has been made since the last planned moment. A weekly backup planned for
    // a Sunday on which the server was off is therefore made when it is next on, and not left out
    // until the Sunday after, when it may be off again. A time more
    // than a day "in the future" was written while the clock was ahead and says nothing about the
    // plan; less than that is the hour that comes twice in autumn, or a clock set right.
    // A schedule just set counts as missed too: one backup too many does no harm, and saving the
    // settings must not cancel one that is still owed.
    internal static bool IsDue(BackupSchedule schedule, DateTime? lastRun, DateTime now) =>
        lastRun is not { } last || last > now.AddDays(1) || last < LastPlanned(schedule, now);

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

    // The missing and damaged files administrators have been told about, so that a file lost for good is not
    // reported again with every backup. Kept in memory: after a restart they are told once more.
    private HashSet<string> _reportedGaps = [];

    private async Task NotifyIncompleteAsync(NpgsqlConnection conn, BackupGaps gaps, string fileName)
    {
        List<string> now = [.. gaps.Missing, .. gaps.Damaged];
        var news = now.Any(path => !_reportedGaps.Contains(path));
        _reportedGaps = [.. now];   // one that is back and goes missing again is news again
        if (!news)
            return;
        foreach (var adminId in await Notifications.AdminIdsAsync(conn))
            await Notifications.NotifyAsync(conn, logger, adminId, "backup_incomplete", new { count = gaps.Missing.Count, damaged = gaps.Damaged.Count, fileName });
    }

    // The newest `keep` stay, `justMade` always among them. Names carry the date, and one from a
    // time when the clock was ahead sorts as the newest forever: such backups used to fill all the
    // places, and every new backup was deleted the moment it was made. They count as the oldest.
    internal static void PruneOldBackups(string folder, int keep, string justMade, DateTime now)
    {
        if (!Directory.Exists(folder))
            return;

        var tomorrow = FormattableString.Invariant($"pdm-auto-backup-{now.AddDays(1):yyyy-MM-dd_HHmm}.zip");
        var old = Directory.GetFiles(folder, "pdm-auto-backup-*.zip")
            .Select(path => (Path: path, Name: Path.GetFileName(path)))
            .Where(f => f.Name != justMade)
            .OrderBy(f => string.CompareOrdinal(f.Name, tomorrow) > 0)
            .ThenByDescending(f => f.Name, StringComparer.Ordinal)
            .Skip(keep - 1);

        foreach (var (path, _) in old)
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }
}

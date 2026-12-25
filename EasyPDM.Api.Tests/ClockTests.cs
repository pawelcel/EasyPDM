using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace EasyPDM.Api.Tests;

// Dates and the server's clock: a clock put back, days the server was off, the turn of the year,
// daylight saving time, calendars other than the Gregorian one.
[Collection("EasyPDM database")]
public class ClockTests
{
    private static async Task SqlAsync(string sql, Guid id)
    {
        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", id);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task StatusAsync(HttpClient client, Guid item, string status, string? comment = null) =>
        Assert.True((await client.PatchAsJsonAsync($"/api/items/{item}/status", new { status, comment })).IsSuccessStatusCode, status);

    [Fact]
    public async Task A_new_revision_has_no_approval_after_the_clock_was_put_back()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var project = await admin.CreateProjectAsync($"Clock {Guid.NewGuid()}");
        var part = await admin.CreateNodeAsync(project, "Bracket", "part");

        await StatusAsync(admin, part, "sprawdzany");
        await StatusAsync(admin, part, "wydany");
        // The clock was an hour fast when revision A was released, and was then set right.
        await SqlAsync("UPDATE item_status_history SET changed_at = changed_at + interval '1 hour' WHERE item_id = @id;", part);
        await StatusAsync(admin, part, "w_pracy", "B");

        var block = await admin.GetFromJsonAsync<JsonElement>($"/api/items/{part}/title-block");
        var text = block.ToString();
        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        var (drawn, approved) = await TitleBlockEndpoints.SignaturesAsync(conn, part);
        Assert.True(drawn is null && approved is null, "Revision B, in progress, carries the signatures of A: " + text);

        // And once B is reviewed and released, they are B's own.
        await StatusAsync(admin, part, "sprawdzany");
        await StatusAsync(admin, part, "wydany");
        (drawn, approved) = await TitleBlockEndpoints.SignaturesAsync(conn, part);
        Assert.True(approved!.Value.At < DateTime.UtcNow.AddMinutes(5), "B shows the time A was approved at");
        Assert.NotNull(drawn);
    }

    [Fact]
    public async Task The_clients_latest_answer_counts_after_the_clock_was_put_back()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var project = await admin.CreateProjectAsync($"Clock {Guid.NewGuid()}");
        var part = await admin.CreateNodeAsync(project, "Cover", "part");
        await StatusAsync(admin, part, "sprawdzany");
        await StatusAsync(admin, part, "wydany");
        async Task AnswerAsync(string result)
        {
            using var form = new MultipartFormDataContent { { new StringContent(result), "result" }, { new StringContent("by phone"), "comment" } };
            var response = await admin.PostAsync($"/api/projects/{project}/items/{part}/client-verifications", form);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }
        await AnswerAsync("zweryfikowany");
        await SqlAsync("UPDATE item_client_verifications SET created_at = created_at + interval '1 hour' WHERE item_id = @id;", part);
        await AnswerAsync("do_poprawy");

        var overview = await admin.GetFromJsonAsync<JsonElement>($"/api/projects/{project}/client-verifications");
        Assert.Equal("do_poprawy", overview.EnumerateArray().Single().GetProperty("result").GetString());
        var list = await admin.GetFromJsonAsync<JsonElement>($"/api/projects/{project}/items/{part}/client-verifications");
        Assert.Equal("do_poprawy", list.EnumerateArray().First().GetProperty("result").GetString());
    }

    // 2026-12-27 is a Sunday.
    private static BackupSchedule Weekly() => new(true, "weekly", 0, null, 2, 30, null, 5);
    private static BackupSchedule Monthly(int day) => new(true, "monthly", null, day, 2, 30, null, 5);
    private static readonly BackupSchedule Daily = new(true, "daily", null, null, 2, 30, null, 5);
    private static DateTime At(string time) => DateTime.Parse(time, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    // On the day, from the planned minute on.
    [InlineData("2026-12-27 02:29", "2026-12-20 02:30", false)]
    [InlineData("2026-12-27 02:30", "2026-12-20 02:30", true)]
    // The server was off on Sunday: on Monday, and also after the turn of the year.
    [InlineData("2026-12-28 07:00", "2026-12-20 02:30", true)]
    [InlineData("2027-01-02 07:00", "2026-12-20 02:30", true)]
    // Made up for on Monday: nothing more until the next Sunday, which is then on time.
    [InlineData("2026-12-29 07:00", "2026-12-28 07:00", false)]
    [InlineData("2027-01-03 02:30", "2026-12-28 07:00", true)]
    // Made while the clock was a year ahead.
    [InlineData("2026-12-28 07:00", "2027-12-26 02:30", true)]
    public void A_weekly_backup_is_made_up_for(string now, string lastRun, bool due) =>
        Assert.Equal(due, ScheduledBackupService.IsDue(Weekly(), At(lastRun), At(now)));

    [Theory]
    [InlineData(31, "2027-02-28 02:30", "2027-01-31 02:30", true)]    // a month without the day
    [InlineData(31, "2027-02-27 12:00", "2027-01-31 02:30", false)]
    [InlineData(31, "2028-02-29 02:30", "2028-01-31 02:30", true)]    // a leap year
    [InlineData(31, "2027-01-04 07:00", "2026-11-30 02:30", true)]    // closed from 31 December to 4 January
    [InlineData(1, "2027-01-01 02:30", "2026-12-01 02:30", true)]
    [InlineData(1, "2027-01-01 02:29", "2026-12-01 02:30", false)]
    public void A_monthly_backup_is_made_up_for(int day, string now, string lastRun, bool due) =>
        Assert.Equal(due, ScheduledBackupService.IsDue(Monthly(day), At(lastRun), At(now)));

    [Theory]
    [InlineData("2027-01-01 02:30", "2026-12-31 02:30", true)]
    [InlineData("2027-01-01 01:00", "2026-12-31 02:30", false)]
    // The night the clock goes back 02:30 comes twice; the night it goes forward, not at all.
    [InlineData("2026-10-25 02:30", "2026-10-25 02:30", false)]
    [InlineData("2026-10-25 02:00", "2026-10-25 02:59", false)]
    [InlineData("2027-03-28 03:00", "2027-03-27 02:30", true)]
    public void A_daily_backup_is_made_once_a_day(string now, string lastRun, bool due) =>
        Assert.Equal(due, ScheduledBackupService.IsDue(Daily, At(lastRun), At(now)));

    // Made up for in the morning, it is made again in the evening: otherwise the evening's would
    // slip past midnight, and with it every later one.
    [Fact]
    public void A_late_evening_backup_keeps_its_hour()
    {
        var evening = Daily with { Hour = 23, Minute = 50 };
        Assert.True(ScheduledBackupService.IsDue(evening, At("2026-12-28 23:50"), At("2026-12-30 08:00")));
        Assert.False(ScheduledBackupService.IsDue(evening, At("2026-12-30 08:00"), At("2026-12-30 23:49")));
        Assert.True(ScheduledBackupService.IsDue(evening, At("2026-12-30 08:00"), At("2026-12-30 23:50")));
        Assert.False(ScheduledBackupService.IsDue(evening, At("2026-12-30 23:50"), At("2026-12-31 00:00")));
    }

    [Fact]
    public void Without_a_backup_yet_one_is_made_at_once() =>
        Assert.True(ScheduledBackupService.IsDue(Weekly(), null, At("2026-12-30 10:01")));

    [Fact]
    public void Backups_dated_in_the_future_do_not_push_out_the_new_one()
    {
        var folder = Directory.CreateTempSubdirectory("easypdm-clock-").FullName;
        try
        {
            foreach (var date in (string[])["2030-01-01_0230", "2030-01-02_0230", "2030-01-03_0230", "2026-12-24_0230", "2026-12-25_0230", "2026-12-26_0230"])
                File.WriteAllText(Path.Combine(folder, $"pdm-auto-backup-{date}.zip"), "x");
            const string made = "pdm-auto-backup-2026-12-26_0230.zip";
            ScheduledBackupService.PruneOldBackups(folder, 4, made, At("2026-12-26 02:30"));
            Assert.Equal(
                ["pdm-auto-backup-2026-12-24_0230.zip", "pdm-auto-backup-2026-12-25_0230.zip", made, "pdm-auto-backup-2030-01-03_0230.zip"],
                Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
            ScheduledBackupService.PruneOldBackups(folder, 1, made, At("2026-12-26 02:30"));
            Assert.Equal([made], Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Theory]
    [InlineData("fa-IR")]   // Persian calendar: 1405
    [InlineData("th-TH")]   // Buddhist: 2569
    [InlineData("ar-SA")]   // Um al-Qura: 1448
    public void Log_files_are_dated_alike_under_every_calendar(string culture)
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new(culture);
            Assert.Equal("easypdm-2026-12-25.log", FileLoggerProvider.FileName(At("2026-12-25 12:00")));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = before; }
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;

namespace EasyPDM.Api.Tests;

[Collection("EasyPDM database")]
public class LoginGuardTests
{
    private const string Password = "good-password-1";

    private static async Task<(string Name, Guid Id)> UserAsync(HttpClient admin)
    {
        var name = "u" + Guid.NewGuid().ToString("N")[..12];
        return (name, await admin.CreateUserAsync(name, Password));
    }

    private static async Task<HttpClient> SignedInAsync(EasyPDMWebApplicationFactory factory, string name, string password)
    {
        var client = factory.CreateClient();
        await client.LoginAsync(name, password);
        return client;
    }

    [Fact]
    public async Task Guesses_sent_all_at_once_meet_the_same_limit()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await SignedInAsync(factory, "admin", "admin");
        var (name, _) = await UserAsync(admin);
        using var anyone = factory.CreateClient();
        var answers = await Task.WhenAll(Enumerable.Range(0, 40).Select(async i =>
            (await anyone.PostAsJsonAsync("/api/auth/login", new { username = name, password = $"guess-{i}" })).StatusCode));
        Assert.Equal(10, answers.Count(a => a == HttpStatusCode.BadRequest));
        Assert.Equal(30, answers.Count(a => a == HttpStatusCode.TooManyRequests));
        // Right ones at once are all let in.
        var (other, _) = await UserAsync(admin);
        var good = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
            (await anyone.PostAsJsonAsync("/api/auth/login", new { username = other, password = Password })).StatusCode));
        Assert.All(good, a => Assert.Equal(HttpStatusCode.OK, a));
    }

    [Fact]
    public async Task The_current_password_cannot_be_guessed_from_an_open_session_and_the_owner_can_still_log_in()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await SignedInAsync(factory, "admin", "admin");
        var (name, _) = await UserAsync(admin);
        using var open = await SignedInAsync(factory, name, Password);
        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.BadRequest, (await open.PatchAsJsonAsync("/api/auth/password", new { currentPassword = $"g{i}", newPassword = "another-one-1" })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await open.PatchAsJsonAsync("/api/auth/password", new { currentPassword = Password, newPassword = "another-one-1" })).StatusCode);
        using var again = await SignedInAsync(factory, name, Password);
    }

    [Fact]
    public async Task An_administrator_gives_their_own_password_to_change_any()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await SignedInAsync(factory, "admin", "admin");
        var (name, id) = await UserAsync(admin);
        (await admin.PatchAsJsonAsync($"/api/users/{id}", new { role = "admin" })).EnsureSuccessStatusCode();
        using var second = await SignedInAsync(factory, name, Password);
        var (_, third) = await UserAsync(admin);

        foreach (var target in (Guid[])[id, third])
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await second.PatchAsJsonAsync($"/api/users/{target}", new { password = "changed-one-1" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await second.PatchAsJsonAsync($"/api/users/{target}", new { password = "changed-one-1", currentPassword = "wrong" })).StatusCode);
        }
        (await second.PatchAsJsonAsync($"/api/users/{third}", new { password = "changed-one-1", currentPassword = Password })).EnsureSuccessStatusCode();
        // Anything but the password needs none.
        (await second.PatchAsJsonAsync($"/api/users/{third}", new { displayName = "Third" })).EnsureSuccessStatusCode();
        (await admin.PatchAsJsonAsync($"/api/users/{id}", new { role = "user" })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Nothing_signed_in_with_the_old_password_outlives_its_change()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await SignedInAsync(factory, "admin", "admin");
        for (var round = 0; round < 8; round++)
        {
            var (name, id) = await UserAsync(admin);
            var logins = Enumerable.Range(0, 6).Select(async i =>
            {
                using var client = factory.CreateClient(new() { HandleCookies = false });
                var answer = await client.PostAsJsonAsync(i % 2 == 0 ? "/api/auth/login" : "/api/auth/macro-login", new { username = name, password = Password, client = "CAD" });
                return answer.IsSuccessStatusCode ? (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionToken").GetString() : null;
            }).ToList();
            await Task.Delay(round * 15);
            (await admin.PatchAsJsonAsync($"/api/users/{id}", new { password = "changed-one-1", currentPassword = "admin" })).EnsureSuccessStatusCode();
            foreach (var token in await Task.WhenAll(logins))
            {
                if (token is null) continue;
                using var client = factory.CreateClient(new() { HandleCookies = false });
                client.DefaultRequestHeaders.Add("Cookie", $"pdm_session={token}");
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
            }
        }
    }

    [Theory]
    [InlineData("/api/auth/login", 70_000, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData("/api/auth/macro-login", 70_000, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData("/api/auth/device/start", 70_000, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData("/api/auth/device/token", 70_000, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData("/api/auth/login", 10_000, HttpStatusCode.BadRequest)]
    [InlineData("/api/tags", 30_000_100, HttpStatusCode.RequestEntityTooLarge)]
    public async Task What_is_not_a_file_has_a_limit(string path, int size, HttpStatusCode expected)
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        var body = "{\"password\":\"x\",\"username\":\"" + new string('a', size) + "\"}";
        Assert.Equal(expected, (await client.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"))).StatusCode);
        // A form where no login is needed is not read either.
        if (expected == HttpStatusCode.RequestEntityTooLarge && path.StartsWith("/api/auth"))
            Assert.Equal(expected, (await client.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded"))).StatusCode);
    }

    [Fact]
    public async Task An_address_from_a_proxy_that_is_not_trusted_is_not_shown_as_the_program_s()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await SignedInAsync(factory, "admin", "admin");
        admin.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.7, 203.0.113.9");   // one more hop than is trusted
        var start = await (await admin.PostAsJsonAsync("/api/auth/device/start", new { client = "CAD" })).Content.ReadFromJsonAsync<JsonElement>();
        var shown = await admin.GetFromJsonAsync<JsonElement>($"/api/auth/device/{start.GetProperty("userCode").GetString()}");
        Assert.Equal(JsonValueKind.Null, shown.GetProperty("address").ValueKind);
        Assert.False(shown.GetProperty("sameAddress").GetBoolean());
    }

    [Fact]
    public void Some_connections_are_left_for_the_backup()
    {
        static int Size(string s) => new Npgsql.NpgsqlConnectionStringBuilder(DatabaseConnections.Limited(s)).MaxPoolSize;
        Assert.Equal(60, Size("Host=x;Database=pdm;Username=u;Password=a=b"));
        Assert.Equal(200, Size("Host=x;Maximum Pool Size=200"));
        Assert.Equal(200, Size("Host=x;MaxPoolSize=200"));
        Assert.Equal("a=b", new Npgsql.NpgsqlConnectionStringBuilder(DatabaseConnections.Limited("Host=x;Password='a=b'")).Password);
    }

    [Fact]
    public void Trusted_proxies_are_addresses_and_networks()
    {
        var options = new ForwardedHeadersOptions();
        TrustedProxies.Configure(options, " 10.0.0.5, 172.16.0.0/12 ");
        Assert.Contains(IPAddress.Parse("10.0.0.5"), options.KnownProxies);
        Assert.Contains(options.KnownIPNetworks, n => n.Contains(IPAddress.Parse("172.20.0.3")));
        Assert.Contains(options.KnownIPNetworks, n => n.Contains(IPAddress.Loopback));
        Assert.Throws<InvalidOperationException>(() => TrustedProxies.Configure(new(), "my-proxy"));
    }
}

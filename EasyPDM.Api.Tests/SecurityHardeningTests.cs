using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace EasyPDM.Api.Tests;

// Fixes from the security review of 2026-12-17: the browser-login redirect could be steered to
// another site, uploaded file names could carry a path, a still-default administrator password
// went unmentioned, and a program's sign-in request did not say where it came from.
[Collection("EasyPDM database")]
public class SecurityHardeningTests
{
    private static async Task<string?> RedirectOf(EasyPDMWebApplicationFactory factory, string redirect)
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await client.GetAsync("/api/auth/browser-login?redirect=" + redirect);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location?.OriginalString;
    }

    [Theory]
    [InlineData("/%09/evil.example")]     // a tab, which browsers drop: "//evil.example"
    [InlineData("/%0A/evil.example")]     // a line break, dropped the same way
    [InlineData("/%5Cevil.example")]      // "\" counts as "/" in a browser
    [InlineData("/x/%5C%5Cevil.example")] // anywhere in the path, not only after the first "/"
    [InlineData("//evil.example")]
    [InlineData("https://evil.example")]
    public async Task Browser_login_never_redirects_to_another_site(string redirect)
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        Assert.Equal("/", await RedirectOf(factory, redirect));
    }

    [Fact]
    public async Task Browser_login_keeps_a_local_deep_link_with_a_space_in_a_name()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var target = "/?ticket=abc&name=Base plate";
        Assert.Equal(target, await RedirectOf(factory, Uri.EscapeDataString(target)));
    }

    [Theory]
    [InlineData(@"..\..\Desktop\evil.pdf")]
    [InlineData("../../etc/evil.pdf")]
    [InlineData("C:\\Users\\x\\evil.pdf")]
    public async Task An_uploaded_file_keeps_only_its_own_name(string sentName)
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        var projectId = await client.CreateProjectAsync($"Upload names {Guid.NewGuid()}");

        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes("x")), "file", sentName },
        };
        (await client.PostAsync($"/api/projects/{projectId}/attachments", form)).EnsureSuccessStatusCode();

        var list = await client.GetStringAsync($"/api/projects/{projectId}/attachments");
        Assert.Contains("\"evil.pdf\"", list);
        Assert.DoesNotContain("..", list);
        Assert.DoesNotContain("Desktop", list);
    }

    [Fact]
    public async Task Me_says_when_the_administrator_still_has_the_default_password()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = factory.CreateClient();
        await admin.LoginAsync("admin", "admin");
        var me = await admin.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.True(me.GetProperty("defaultPassword").GetBoolean());

        var username = $"admin{Guid.NewGuid():N}"[..20];
        await admin.CreateUserAsync(username, "a-proper-one-42", role: "admin");
        using var other = factory.CreateClient();
        await other.LoginAsync(username, "a-proper-one-42");
        var otherMe = await other.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.False(otherMe.GetProperty("defaultPassword").GetBoolean());
    }

    [Fact]
    public async Task A_program_sign_in_request_tells_where_it_came_from()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        var program = factory.CreateClient();
        var start = await (await program.PostAsJsonAsync("/api/auth/device/start", new { client = "Some program" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var browser = factory.CreateClient();
        await browser.LoginAsync("admin", "admin");
        var shown = await browser.GetFromJsonAsync<JsonElement>($"/api/auth/device/{start.GetProperty("userCode").GetString()}");
        Assert.True(shown.TryGetProperty("address", out _));
        Assert.True(shown.TryGetProperty("sameAddress", out _));
    }
}

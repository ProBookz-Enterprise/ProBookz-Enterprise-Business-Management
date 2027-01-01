using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ProBookz.Application;
using ProBookz.Infrastructure;

namespace ProBookz.Tests;

/// <summary>
/// These tests use a real PostgreSQL. Set PROBOOKZ_TEST_DB to an administrator connection of a LOCAL server; without it they are
/// reported as skipped, never as passed. Every run makes its own database and a normal (not superuser) login, and drops both.
/// </summary>
public sealed class DbFactAttribute : FactAttribute
{
    public DbFactAttribute() { if (AppFixture.Admin == null) Skip = "Set PROBOOKZ_TEST_DB to run the PostgreSQL tests (README, section 5)."; }
}

/// <summary>The same for a test with several cases.</summary>
public sealed class DbTheoryAttribute : TheoryAttribute
{
    public DbTheoryAttribute() { if (AppFixture.Admin == null) Skip = "Set PROBOOKZ_TEST_DB to run the PostgreSQL tests (README, section 5)."; }
}

[CollectionDefinition("app")]
public sealed class AppCollection : ICollectionFixture<AppFixture>;

public sealed class AppFixture : IAsyncLifetime
{
    public static readonly string? Admin = Environment.GetEnvironmentVariable("PROBOOKZ_TEST_DB");
    private readonly string _name = "pb_test_" + Guid.NewGuid().ToString("N")[..12];
    private readonly string _password = Guid.NewGuid().ToString("N");
    private WebApplicationFactory<Program> _app = null!;

    public string AppDb { get; private set; } = "";
    public string AdminDb { get; private set; } = "";
    public IServiceProvider Services => _app.Services;

    public async Task InitializeAsync()
    {
        if (Admin == null) return;
        await Sql(Admin, $"CREATE ROLE {_name} LOGIN PASSWORD '{_password}' NOSUPERUSER NOBYPASSRLS");
        await Sql(Admin, $"CREATE DATABASE {_name} OWNER {_name}");
        AppDb = new NpgsqlConnectionStringBuilder(Admin) { Database = _name, Username = _name, Password = _password }.ToString();
        AdminDb = new NpgsqlConnectionStringBuilder(Admin) { Database = _name }.ToString();
        await using (var db = Context(AppDb, Guid.Empty)) await db.Database.MigrateAsync();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
            .UseSetting("ConnectionStrings:Default", AppDb)
            .UseSetting("Jwt:Key", Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"))
            .UseSetting("App:AuthAttemptsPerMinute", "100000"));
    }

    public async Task DisposeAsync()
    {
        if (Admin == null) return;
        await _app.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await Sql(Admin, $"DROP DATABASE {_name} WITH (FORCE)");
        await Sql(Admin, $"DROP ROLE {_name}");
    }

    public static AppDbContext Context(string connection, Guid tenant) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).UseSnakeCaseNamingConvention().Options, new FixedTenantContext(tenant));

    public static async Task<object?> Sql(string connection, string sql)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, c);
        return await cmd.ExecuteScalarAsync();
    }

    public Client Anonymous() => new(_app.CreateClient(new() { BaseAddress = new Uri("https://localhost") }));

    /// <summary>A new business with its owner signed in. "full" by default; new sign-ups start on their own plan.</summary>
    public async Task<Client> Business(string name = "Synthetic business", string plan = "full")
    {
        var c = Anonymous();
        await c.SignIn("/auth/register", new { businessName = name, name = name + " owner", email = NewEmail(), password = Client.Password });
        await Sql(AdminDb, $"UPDATE tenants SET plan = '{plan}' WHERE id = '{c.TenantId}'");
        return c;
    }

    public static string NewEmail() => Guid.NewGuid().ToString("N") + "@example.test";

    /// <summary>Invites a person with this role and signs them in.</summary>
    public async Task<Client> Member(Client owner, string role, Guid? staffId = null)
    {
        var link = (await owner.Ok("POST", "/team/invitations", new { email = NewEmail(), role, staffId })).GetProperty("link").GetString()!;
        var c = Anonymous();
        await c.SignIn("/auth/accept-invite", new { token = link[(link.LastIndexOf('/') + 1)..], name = role + " person", password = Client.Password });
        return c;
    }
}

public sealed class Client(HttpClient http)
{
    public const string Password = "synthetic-password";
    public string Token { get; private set; } = "";
    public JsonElement Session { get; private set; }
    public Guid TenantId => Session.GetProperty("current").GetProperty("tenantId").GetGuid();
    public Guid UserId => Session.GetProperty("user").GetProperty("id").GetGuid();
    public string Email => Session.GetProperty("user").GetProperty("email").GetString()!;

    public async Task<JsonElement> SignIn(string path, object body)
    {
        var r = await Ok("POST", path, body);
        Token = r.GetProperty("accessToken").GetString()!;
        Session = r.GetProperty("session");
        return r;
    }

    public void UseToken(string token) => Token = token;

    public async Task<(int Status, JsonElement Body)> Call(string method, string path, object? body = null, string? key = null)
    {
        using var req = new HttpRequestMessage(new HttpMethod(method), "/api/v1" + path);
        if (Token != "") req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        if (key != null) req.Headers.Add("Idempotency-Key", key);
        if (body is string raw) req.Content = new StringContent(raw, System.Text.Encoding.UTF8, "application/json");
        else if (body != null) req.Content = JsonContent.Create(body);
        using var res = await http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        var json = res.Content.Headers.ContentType?.MediaType?.Contains("json") == true && text != "" ? JsonDocument.Parse(text).RootElement : default;
        return ((int)res.StatusCode, json);
    }

    public async Task<string> Text(string path)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1" + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var res = await http.SendAsync(req);
        return await res.Content.ReadAsStringAsync();
    }

    public async Task<int> Status(string method, string path, object? body = null) => (await Call(method, path, body)).Status;

    public async Task<JsonElement> Ok(string method, string path, object? body = null)
    {
        var (s, b) = await Call(method, path, body);
        Assert.True(s is 200 or 204, $"{method} {path} answered {s}: {b}");
        return b;
    }

    /// <summary>The body of a decision with the version that the screen shows now. The path is the one of the decision, such as /records/{id}/approve.</summary>
    public async Task<System.Text.Json.Nodes.JsonObject> Seen(string path, object? body = null)
    {
        var (kind, id) = (path.Split('/')[1], Guid.Parse(path.Split('/')[2]));
        var row = kind == "invoices" ? (await Ok("GET", $"/invoices/{id}")).GetProperty("invoice")
            : (await Ok("GET", kind == "records" ? "/records?from=2000-01-01&to=2100-01-01" : "/" + kind)).EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == id);
        var o = JsonSerializer.SerializeToNode(body ?? new { }, JsonSerializerOptions.Web)!.AsObject();
        o["version"] = row.GetProperty("rowVersion").GetUInt32();
        return o;
    }

    public async Task<Guid> Create(string path, object body) => (await Ok("POST", path, body)).GetProperty("id").GetGuid();
}

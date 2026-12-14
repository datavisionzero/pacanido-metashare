using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// One synthetic member's browser: its own cookie jar and forgery token. Unsafe requests carry the
/// <c>X-Metashare-CSRF</c> header automatically once a session exists. Create one per member with
/// <see cref="TestShare.NewMember"/>.
/// </summary>
public sealed class MemberClient : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal MemberClient(TestShare share)
    {
        Cookies = new CookieContainer();
        Http = share.Factory.CreateDefaultClient(TestShare.BaseAddress, new CookieContainerHandler(Cookies), new CsrfHandler(this));
    }

    public HttpClient Http { get; }

    public CookieContainer Cookies { get; }

    /// <summary>The current session, set by sign-in, registration, and <see cref="RefreshAsync"/>.</summary>
    public SessionDto? Session { get; private set; }

    /// <summary>Set to false to send unsafe requests without the forgery token.</summary>
    public bool SendCsrfToken { get; set; } = true;

    public string Username => Session?.Member.Username ?? throw new InvalidOperationException("Not signed in.");

    public async Task<SessionDto> SignInAsync(string username, string? password = null)
    {
        var session = await PostAsync<SessionDto>("/api/web/session", new { username, password = password ?? TestShare.PasswordFor(username) });
        Session = session;
        return session;
    }

    public async Task SignOutAsync()
    {
        using var response = await Http.DeleteAsync("/api/web/session");
        await Expect(response, HttpStatusCode.NoContent);
        Session = null;
    }

    /// <summary>Reads the bootstrap document and adopts its session, if any.</summary>
    public async Task<BootstrapDto> RefreshAsync()
    {
        var bootstrap = await GetAsync<BootstrapDto>("/api/web/bootstrap");
        Session = bootstrap.Session;
        return bootstrap;
    }

    internal void Adopt(SessionDto session) => Session = session;

    public async Task<T> GetAsync<T>(string path)
    {
        using var response = await Http.GetAsync(path);
        return await Read<T>(response);
    }

    public async Task<T> PostAsync<T>(string path, object body)
    {
        using var response = await Http.PostAsJsonAsync(path, body, Json);
        return await Read<T>(response);
    }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: Json);
        }
        return await Http.SendAsync(request);
    }

    /// <summary>Sends a request that must fail and returns the error body.</summary>
    public async Task<ErrorDto> FailAsync(HttpMethod method, string path, object? body, HttpStatusCode expected)
    {
        using var response = await SendAsync(method, path, body);
        return await ReadError(response, expected);
    }

    public static async Task<T> Read<T>(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException($"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.AbsolutePath} returned {(int)response.StatusCode}: {text}");
        }
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    public static async Task<ErrorDto> ReadError(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected} but got {(int)response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<ErrorDto>(text, Json)!;
    }

    public static async Task Expect(HttpResponseMessage response, HttpStatusCode expected)
    {
        if (response.StatusCode != expected)
        {
            Assert.Fail($"Expected {(int)expected} but got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }
    }

    public void Dispose() => Http.Dispose();

    private sealed class CsrfHandler(MemberClient owner) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var safe = request.Method == HttpMethod.Get || request.Method == HttpMethod.Head || request.Method == HttpMethod.Options;
            if (!safe && owner.SendCsrfToken && owner.Session is { } session)
            {
                request.Headers.Add("X-Metashare-CSRF", session.CsrfToken);
            }
            return base.SendAsync(request, cancellationToken);
        }
    }
}

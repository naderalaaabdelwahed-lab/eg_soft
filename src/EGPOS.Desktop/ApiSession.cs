using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net;
using System.Text.Json;

namespace EGPOS.Desktop;

public static class ApiSession
{
    public static HttpClient Client { get; } = new()
    {
        BaseAddress = CreateApiBaseAddress(),
        Timeout = TimeSpan.FromSeconds(15)
    };

    public static bool IsAuthenticated => !string.IsNullOrWhiteSpace(AccessToken);
    public static string? AccessToken { get; private set; }
    private static string? _refreshToken;
    private static DateTimeOffset _expiresAt;

    public static async Task<(bool Success, string? Error)> LoginAsync(string email, string password)
    {
        try
        {
            using var response = await Client.PostAsJsonAsync(
                "api/auth/login",
                new { email, password });

            if (!response.IsSuccessStatusCode)
                return (false, response.StatusCode == System.Net.HttpStatusCode.TooManyRequests
                    ? "محاولات دخول كثيرة. انتظر دقيقة ثم حاول مرة أخرى."
                    : "بيانات الدخول غير صحيحة أو تعذر تسجيل الدخول.");

            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            if (!json.RootElement.TryGetProperty("accessToken", out var tokenElement) ||
                string.IsNullOrWhiteSpace(tokenElement.GetString()))
                return (false, "استجابة تسجيل الدخول غير مكتملة.");

            AccessToken = tokenElement.GetString();
            _refreshToken = json.RootElement.TryGetProperty("refreshToken", out var refreshElement)
                ? refreshElement.GetString()
                : null;
            var expiresIn = json.RootElement.TryGetProperty("expiresIn", out var expiryElement) &&
                            expiryElement.TryGetInt32(out var seconds) ? seconds : 3600;
            _expiresAt = DateTimeOffset.UtcNow.AddSeconds(expiresIn);
            Client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", AccessToken);
            return (true, null);
        }
        catch (HttpRequestException)
        {
            return (false, "تعذر الاتصال بالخادم. تأكد من تشغيل الـ API والإنترنت.");
        }
        catch (TaskCanceledException)
        {
            return (false, "انتهت مهلة الاتصال بالخادم.");
        }
        catch (JsonException)
        {
            return (false, "استجابة الخادم غير مفهومة.");
        }
    }

    public static async Task<T?> GetFromJsonAsync<T>(string requestUri)
    {
        await RefreshIfNeededAsync();
        using var response = await Client.GetAsync(requestUri);
        if (response.StatusCode == HttpStatusCode.Unauthorized && await RefreshAsync())
        {
            using var retry = await Client.GetAsync(requestUri);
            retry.EnsureSuccessStatusCode();
            return await retry.Content.ReadFromJsonAsync<T>();
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>();
    }

    private static async Task RefreshIfNeededAsync()
    {
        if (!string.IsNullOrWhiteSpace(_refreshToken) &&
            DateTimeOffset.UtcNow >= _expiresAt.AddSeconds(-60))
            await RefreshAsync();
    }

    private static async Task<bool> RefreshAsync()
    {
        if (string.IsNullOrWhiteSpace(_refreshToken))
            return false;

        try
        {
            using var response = await Client.PostAsJsonAsync(
                "api/auth/refresh",
                new { refreshToken = _refreshToken });
            if (!response.IsSuccessStatusCode)
            {
                Logout();
                return false;
            }

            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            if (!json.RootElement.TryGetProperty("accessToken", out var accessElement) ||
                !json.RootElement.TryGetProperty("refreshToken", out var refreshElement) ||
                string.IsNullOrWhiteSpace(accessElement.GetString()) ||
                string.IsNullOrWhiteSpace(refreshElement.GetString()))
            {
                Logout();
                return false;
            }

            AccessToken = accessElement.GetString();
            _refreshToken = refreshElement.GetString();
            var expiresIn = json.RootElement.TryGetProperty("expiresIn", out var expiryElement) &&
                            expiryElement.TryGetInt32(out var seconds) ? seconds : 3600;
            _expiresAt = DateTimeOffset.UtcNow.AddSeconds(expiresIn);
            Client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", AccessToken);
            return true;
        }
        catch
        {
            Logout();
            return false;
        }
    }

    public static async Task LogoutAsync()
    {
        try
        {
            await RefreshIfNeededAsync();
            if (!string.IsNullOrWhiteSpace(AccessToken))
                using (await Client.PostAsync("api/auth/logout", null)) { }
        }
        catch
        {
            // Always clear local credentials even if the network is unavailable.
        }
        finally
        {
            Logout();
        }
    }

    public static void Logout()
    {
        AccessToken = null;
        _refreshToken = null;
        _expiresAt = DateTimeOffset.MinValue;
        Client.DefaultRequestHeaders.Authorization = null;
    }

    private static Uri CreateApiBaseAddress()
    {
        var configuredAddress = Environment.GetEnvironmentVariable("EGPOS_API_BASE_URL");
        var address = string.IsNullOrWhiteSpace(configuredAddress)
            ? "http://localhost:5097/"
            : configuredAddress.Trim();

        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("EGPOS_API_BASE_URL must be an absolute HTTP or HTTPS URL.");

        if (!uri.IsLoopback && uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("EGPOS_API_BASE_URL must use HTTPS for remote servers.");

        return uri.AbsoluteUri.EndsWith("/", StringComparison.Ordinal)
            ? uri
            : new Uri(uri.AbsoluteUri + "/");
    }
}

using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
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

    public static void Logout()
    {
        AccessToken = null;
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

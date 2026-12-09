using System.Net;
using System.Text;
using System.Text.Json;

namespace CSM.Web.Services;

public sealed class ApiErrorNotificationHandler(
    UiNotificationService notifications,
    SessionRedirectState sessionRedirect) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);

        if (response.IsSuccessStatusCode)
            return response;

        // Login failures must remain on the login page.
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            var isLoginRequest =
                request.RequestUri?.AbsolutePath.EndsWith(
                    "/auth/login",
                    StringComparison.OrdinalIgnoreCase) == true;

            var hasBearerToken =
                string.Equals(
                    request.Headers.Authorization?.Scheme,
                    "Bearer",
                    StringComparison.OrdinalIgnoreCase);

            if (!isLoginRequest && hasBearerToken)
                await sessionRedirect.RedirectToLoginAsync();

            return response;
        }

        var content = response.Content;
        var bytes = await content.ReadAsByteArrayAsync(cancellationToken);

        var replacement = new ByteArrayContent(bytes);

        foreach (var header in content.Headers)
            replacement.Headers.TryAddWithoutValidation(
                header.Key,
                header.Value);

        response.Content = replacement;

        var fallback =
            $"Request failed: {(int)response.StatusCode} " +
            $"{response.ReasonPhrase ?? response.StatusCode.ToString()}.";

        var message = ExtractErrorMessage(bytes, fallback);

        notifications.Show(message, UiNotificationType.Error);

        return response;
    }

    private static string ExtractErrorMessage(
        byte[] bytes,
        string fallback)
    {
        if (bytes.Length == 0)
            return fallback;

        var body = Encoding.UTF8.GetString(bytes).Trim();

        if (string.IsNullOrWhiteSpace(body))
            return fallback;

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            if (root.ValueKind == JsonValueKind.String)
                return root.GetString() ?? fallback;

            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[]
                {
                    "message",
                    "detail",
                    "error"
                })
                {
                    if (TryGetProperty(root, name, out var value) &&
                        value.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(value.GetString()))
                    {
                        return value.GetString()!;
                    }
                }

                if (TryGetProperty(root, "errors", out var errors))
                {
                    var messages = new List<string>();
                    CollectErrorMessages(errors, messages);

                    if (messages.Count > 0)
                        return string.Join(" ", messages);
                }

                if (TryGetProperty(root, "title", out var title) &&
                    title.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(title.GetString()))
                {
                    return title.GetString()!;
                }
            }
        }
        catch (JsonException)
        {
            // Use plain-text response when it is safe to display.
        }

        if (!body.StartsWith("<") && body.Length <= 1000)
            return body;

        return fallback;
    }

    private static bool TryGetProperty(
        JsonElement element,
        string name,
        out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(
                property.Name,
                name,
                StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static void CollectErrorMessages(
        JsonElement element,
        List<string> messages)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            var value = element.GetString();

            if (!string.IsNullOrWhiteSpace(value))
                messages.Add(value);

            return;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                CollectErrorMessages(item, messages);

            return;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
                CollectErrorMessages(property.Value, messages);
        }
    }


    protected override void Dispose(bool disposing)
    {
        if (disposing)

        base.Dispose(disposing);
    }
}

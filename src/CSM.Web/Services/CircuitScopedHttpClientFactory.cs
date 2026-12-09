using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace CSM.Web.Services;

public sealed class CircuitScopedHttpClientFactory(
    IHttpMessageHandlerFactory handlerFactory,
    IOptionsMonitor<HttpClientFactoryOptions> options,
    UiNotificationService notifications,
    SessionRedirectState sessionRedirect) : IHttpClientFactory
{
    public HttpClient CreateClient(string name)
    {
        var handler = new ApiErrorNotificationHandler(notifications, sessionRedirect)
        {
            InnerHandler = handlerFactory.CreateHandler(name)
        };

        var client = new HttpClient(handler, disposeHandler: true);

        foreach (var configure in options.Get(name).HttpClientActions)
            configure(client);

        return client;
    }
}

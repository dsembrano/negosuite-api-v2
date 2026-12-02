using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Negosuite.Api.CompatibilityTests;

public sealed class AiChatRetirementTests
{
    public static IEnumerable<object[]> RemovedRoutes()
    {
        foreach (var authenticated in new[] { false, true })
            foreach (var route in new[] {
                ("GET", "/api/ai/test"), ("POST", "/api/ai/query"),
                ("GET", "/api/chats?userId=1"), ("GET", "/api/chats/messages?chatSessionId=retired"),
                ("PUT", "/api/chats/retired"), ("DELETE", "/api/chats/retired") })
                yield return new object[] { route.Item1, route.Item2, authenticated };
    }

    [Theory, MemberData(nameof(RemovedRoutes))]
    public async Task Removed_routes_are_unavailable_with_or_without_a_valid_token(string method, string path, bool authenticated)
    {
        // The unreachable database ensures removal does not execute a legacy action/filter.
        using var host = new ApiHost();
        if (authenticated)
        {
            host.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiHost.Token(userId: 1));
            host.Client.DefaultRequestHeaders.Add("configUuid", "retired-company");
        }
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT") request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Swagger_excludes_retired_routes_and_keeps_business_routes()
    {
        using var host = new ApiHost();
        using var document = JsonDocument.Parse(await host.Client.GetStringAsync("/swagger/v1/swagger.json"));
        var paths = document.RootElement.GetProperty("paths");
        Assert.DoesNotContain(paths.EnumerateObject(), p => p.Name.StartsWith("/api/ai", StringComparison.OrdinalIgnoreCase)
            || p.Name.StartsWith("/api/chats", StringComparison.OrdinalIgnoreCase));
        Assert.True(paths.TryGetProperty("/api/customers", out _));
        Assert.True(paths.TryGetProperty("/api/auth/sign-in", out _));
        Assert.True(paths.TryGetProperty("/api/sales-invoices", out _));
    }
}

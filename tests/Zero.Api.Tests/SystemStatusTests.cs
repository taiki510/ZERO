using System.Net;
using System.Net.Http.Json;
using Zero.Modules.Platform;

namespace Zero.Api.Tests;

[TestClass(DisableParallelization = true)] // 1つのアプリ・DBをクラスの試験で共有するので、ほかの試験と重ねない（TestParallelization.cs、#380）
public sealed class SystemStatusTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Status_reports_ok_with_database_instance_id()
    {
        using var client = factory.CreateClient();

        var status = await client.GetFromJsonAsync<SystemStatus>(new Uri("/api/system/status", UriKind.Relative), Ct);

        Assert.NotNull(status);
        Assert.Equal("ok", status.Status);
        Assert.NotEqual(Guid.Empty, status.InstanceId);
    }

    [Fact]
    public async Task Instance_id_is_stable_across_requests()
    {
        using var client = factory.CreateClient();
        var uri = new Uri("/api/system/status", UriKind.Relative);

        var first = await client.GetFromJsonAsync<SystemStatus>(uri, Ct);
        var second = await client.GetFromJsonAsync<SystemStatus>(uri, Ct);

        Assert.Equal(first?.InstanceId, second?.InstanceId);
    }

    [Fact]
    public async Task Unknown_api_route_returns_404_instead_of_the_web_page()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/api/does-not-exist", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Responses_carry_security_headers()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/healthz", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        // 問診の画像を blob: で出すために img-src だけを広げる（#546）。ほかは同じオリジンだけのまま
        Assert.Equal(
            "default-src 'self'; img-src 'self' blob:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'",
            response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }
}

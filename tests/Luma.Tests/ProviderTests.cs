using System.Net;
using System.Net.Http;
using Luma.Core;
using Luma.Providers;

namespace Luma.Tests;

public class ProviderErrorMappingTests
{
    [Fact]
    public void Gemini_400_api_key_invalid_is_an_invalid_key()
    {
        const string body = "{\"error\":{\"code\":400,\"message\":\"API key not valid. Please pass a valid API key.\",\"status\":\"INVALID_ARGUMENT\",\"details\":[{\"reason\":\"API_KEY_INVALID\"}]}}";
        var ex = ProviderException.FromStatus(ProviderId.Gemini, HttpStatusCode.BadRequest, body, null);
        Assert.Equal(ProviderFailure.InvalidKey, ex.Failure);
    }

    [Fact]
    public void Other_400s_stay_bad_requests_and_429_carries_retry_after()
    {
        Assert.Equal(ProviderFailure.BadRequest, ProviderException.FromStatus(ProviderId.Gemini, HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"Invalid JSON payload\"}}", null).Failure);
        var limited = ProviderException.FromStatus(ProviderId.Gemini, (HttpStatusCode)429, "{}", TimeSpan.FromSeconds(12));
        Assert.Equal(ProviderFailure.RateLimited, limited.Failure);
        Assert.Equal(TimeSpan.FromSeconds(12), limited.RetryAfter);
        Assert.Equal(ProviderFailure.Transient, ProviderException.FromStatus(ProviderId.Gemini, HttpStatusCode.ServiceUnavailable, "", null).Failure);
    }

    [Fact]
    public async Task An_unreachable_endpoint_is_reported_as_a_network_problem()
    {
        // Real socket failure against a closed local port (no internet access needed).
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:9/");
        var ex = await Assert.ThrowsAsync<ProviderException>(() => Http.SendAsync(ProviderId.Gemini, request, CancellationToken.None, stream: false));
        Assert.Equal(ProviderFailure.Network, ex.Failure);
        Assert.Contains("internet", ex.Message);
    }
}

/// <summary>
/// Live calls to Google with a deliberately fake key (no real credentials involved).
/// Run with: dotnet test --filter Category=Live
/// </summary>
[Trait("Category", "Live")]
public class GeminiLiveRejectionTests
{
    [Fact]
    public async Task Google_rejects_a_fake_key_and_Luma_classifies_it_as_invalid()
    {
        var gemini = new GeminiChat();
        var ex = await Assert.ThrowsAsync<ProviderException>(() => gemini.ListModelsAsync("luma-test-invalid-key-0000000000", CancellationToken.None));
        Assert.Equal(ProviderFailure.InvalidKey, ex.Failure);
    }

    [Fact]
    public async Task A_streamed_request_with_a_fake_key_fails_before_any_output()
    {
        var gemini = new GeminiChat();
        var request = new ChatRequest { Model = "gemini-3.6-flash", Messages = { new ChatMessage { Role = ChatRole.User, Text = "Say hi." } }, MaxOutputTokens = 16 };
        var streamed = "";
        var ex = await Assert.ThrowsAsync<ProviderException>(() => gemini.StreamAsync("luma-test-invalid-key-0000000000", request, t => streamed += t, CancellationToken.None));
        Assert.Equal(ProviderFailure.InvalidKey, ex.Failure);
        Assert.False(ex.OutputStarted);
        Assert.Equal("", streamed);
    }
}

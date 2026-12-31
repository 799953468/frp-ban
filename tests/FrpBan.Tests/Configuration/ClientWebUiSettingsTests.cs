using FrpBan.Client.Configuration;
using Xunit;

namespace FrpBan.Tests.Configuration;

public sealed class ClientWebUiSettingsTests
{
    private const string ClientToken = "test-client-secret-at-least-32-characters";
    private const string UiToken = "test-client-ui-secret-at-least-32-characters";

    [Fact]
    public void ClientWebUi_IsDisabledByDefaultAndNeedsNoSecret()
    {
        var settings = new ClientSettings { Token = ClientToken };
        Assert.False(settings.WebUi.Enabled);
        Assert.Equal("http://127.0.0.1:9001", settings.WebUi.ListenUrl);
        Assert.Empty(settings.Validate());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("CHANGE_ME_TO_A_LONG_RANDOM_SECRET")]
    [InlineData("test token containing spaces and over 32 characters")]
    [InlineData("test-token-containing-非ascii-over32-characters")]
    [InlineData(ClientToken)]
    public void EnabledClientWebUi_RejectsInvalidAndSharedTokens(string? token)
    {
        var settings = new ClientSettings
        {
            Token = ClientToken,
            WebUi = new ClientWebUiSettings { Enabled = true, Token = token! },
        };
        Assert.True(new ClientSettingsValidator().Validate(null, settings).Failed);
    }

    [Fact]
    public void EnabledClientWebUi_RejectsOversizedToken()
    {
        var settings = new ClientWebUiSettings { Enabled = true, Token = new string('x', 257) };
        Assert.NotEmpty(settings.Validate(ClientToken));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://127.0.0.1:9001")]
    [InlineData("127.0.0.1:9001")]
    [InlineData("http://127.0.0.1:0")]
    [InlineData("http://127.0.0.1:70000")]
    [InlineData("http://127.0.0.1:9001/")]
    [InlineData("http://127.0.0.1:9001/ui")]
    [InlineData("http://127.0.0.1:9001?a=1")]
    [InlineData("http://127.0.0.1:9001#top")]
    [InlineData("http://user:pass@127.0.0.1:9001")]
    [InlineData("http://127.0.0.1:9001 ")]
    public void EnabledClientWebUi_RejectsInvalidListenUrls(string? url)
    {
        var settings = new ClientWebUiSettings { Enabled = true, Token = UiToken, ListenUrl = url! };
        Assert.NotEmpty(settings.Validate(ClientToken));
    }

    [Theory]
    [InlineData("http://127.0.0.1:9001")]
    [InlineData("http://[::1]:9001")]
    [InlineData("http://localhost:9001")]
    [InlineData("http://0.0.0.0:9001")]
    [InlineData("https://127.0.0.1:9444")]
    public void EnabledClientWebUi_AcceptsValidListenUrls(string url)
    {
        var settings = new ClientWebUiSettings { Enabled = true, Token = UiToken, ListenUrl = url };
        Assert.Empty(settings.Validate(ClientToken));
    }

    [Theory]
    [InlineData("hostname.example")]
    [InlineData("192.0.2.1/24")]
    [InlineData("2001:db8::/129")]
    public void EnabledClientWebUi_ValidatesAllowedNetworks(string address)
    {
        var settings = new ClientWebUiSettings
        {
            Enabled = true,
            Token = UiToken,
            AllowedAddresses = [address],
        };
        Assert.NotEmpty(settings.Validate(ClientToken));
    }

    [Fact]
    public void EnabledClientWebUi_AcceptsValidNetworksAndEmptyListAndRejectsNull()
    {
        var settings = new ClientWebUiSettings
        {
            Enabled = true,
            Token = UiToken,
            AllowedAddresses = ["127.0.0.1", "::1", "192.0.2.0/24", "2001:db8::/32"],
        };
        Assert.Empty(settings.Validate(ClientToken));

        settings.AllowedAddresses = [];
        Assert.Empty(settings.Validate(ClientToken));

        settings.AllowedAddresses = null!;
        Assert.NotEmpty(settings.Validate(ClientToken));
    }

    [Fact]
    public void NullWebUiObject_FailsValidation()
    {
        var settings = new ClientSettings { Token = ClientToken, WebUi = null! };
        Assert.True(new ClientSettingsValidator().Validate(null, settings).Failed);
    }
}

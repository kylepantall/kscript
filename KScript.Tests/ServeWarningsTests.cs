namespace KScript.Tests;

/// <summary>kscript serve warns before it starts when a reachable server would show error details, or a production one has no KSCRIPT_SECRET.</summary>
public sealed class ServeWarningsTests
{
    private static List<string> Warnings(string host, string environment, bool inDocker = false, string secret = null) =>
        ServeWarnings.For(host, environment, inDocker, name => name == "KSCRIPT_SECRET" ? secret : null).ToList();

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("*")]
    [InlineData("192.168.1.20")]
    public void A_reachable_server_outside_production_is_warned_about(string host) =>
        Assert.Contains("which other computers can reach, outside production", Assert.Single(Warnings(host, null)));

    [Theory]
    [InlineData(null)]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    public void A_server_only_this_computer_reaches_is_not(string host) => Assert.Empty(Warnings(host, "development"));

    [Fact]
    public void A_development_container_is_not_warned_about() => Assert.Empty(Warnings("0.0.0.0", null, inDocker: true));

    [Fact]
    public void Production_without_a_secret_is_warned_about()
    {
        Assert.Contains("KSCRIPT_SECRET isn't set", Assert.Single(Warnings("0.0.0.0", "production")));
        Assert.Empty(Warnings("0.0.0.0", "production", secret: "long random value"));
    }
}

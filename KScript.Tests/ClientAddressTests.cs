using KScript.Projects;
using KScript.Runtime;

namespace KScript.Tests;

public sealed class ClientAddressTests
{
    [Theory]
    [InlineData("2001:db8:1:2:aaaa::1", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:ffff:ffff:ffff:ffff", "2001:db8:1:2::/64")]
    [InlineData("2001:db8::1", "2001:db8:0:0::/64")]
    [InlineData("::ffff:203.0.113.9", "203.0.113.9")]
    [InlineData("203.0.113.9", "203.0.113.9")]
    public void Addresses_are_counted_by_machine_and_IPv6_by_its_64(string ip, string group) =>
        Assert.Equal(group, ClientAddress.Group(ip));

    [Fact]
    public void A_forwarded_address_is_believed_only_with_the_proxys_secret()
    {
        string secret = new('s', 40);
        Func<string, string> Headers(string proof) => name => name switch
        {
            "X-Edge-Proxy" => proof,
            "X-Forwarded-For" => "198.51.100.1, 198.51.100.7",
            _ => null,
        };
        Assert.Equal("198.51.100.7", ClientAddress.Of("10.0.0.5", Headers(secret), "X-Edge-Proxy", secret));
        Assert.Equal("10.0.0.5", ClientAddress.Of("10.0.0.5", Headers("wrong"), "X-Edge-Proxy", secret));
        Assert.Equal("10.0.0.5", ClientAddress.Of("10.0.0.5", Headers(null), "X-Edge-Proxy", secret));
        Assert.Equal("10.0.0.5", ClientAddress.Of("10.0.0.5", Headers(secret), "X-Edge-Proxy", null));
    }

    [Fact]
    public void The_proxy_and_headers_settings_are_read()
    {
        var project = ProjectConfig.Parse("""{"http":{"proxy":{"secret_env":"EDGE","header":"X-Edge-Proxy"},"headers":{"X-Frame-Options":"DENY"}}}""", "/tmp/kscript.json");
        Assert.Empty(project.Warnings);
        Assert.Equal("EDGE", project.Http.ProxySecretEnv);
        Assert.Equal("X-Edge-Proxy", project.Http.ProxyHeader);
        Assert.Equal("DENY", project.Http.Headers["X-Frame-Options"]);
        Assert.NotEmpty(ProjectConfig.Parse("""{"http":{"headers":{"Bad Name":"x"}}}""", "/tmp/kscript.json").Warnings);
    }
}

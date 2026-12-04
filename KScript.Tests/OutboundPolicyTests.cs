using System.Globalization;
using System.Net;
using System.Text;
using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// Code answering a served request can't call addresses inside the server's network with @api or @download, unless
/// http.outbound.allow lists the host; a redirect or a name that resolves elsewhere can't get round it.
/// </summary>
public sealed class OutboundPolicyTests : IDisposable
{
    private readonly HttpListener listener = new HttpListener();
    private readonly int port = TestServer.FreePort();

    public OutboundPolicyTests()
    {
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch (Exception) { return; }
                if (ctx.Request.Url!.AbsolutePath == "/hop")
                {
                    ctx.Response.StatusCode = 302;
                    ctx.Response.RedirectLocation = $"http://127.0.0.1:{port}/";
                }
                else ctx.Response.OutputStream.Write(Encoding.UTF8.GetBytes("inside"));
                ctx.Response.Close();
            }
        });
    }

    public void Dispose()
    {
        OutboundPolicy.Use(null);
        listener.Stop();
        listener.Close();
    }

    private static string Run(string code, OutboundPolicy policy)
    {
        OutboundPolicy.Use(policy);
        try
        {
            var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
            new Interpreter(KScriptHost.ForText(output), options: new InterpreterOptions { Timeout = TimeSpan.FromSeconds(20) })
                .RunText("import KScript.Net\n" + code + "\n", Path.Combine(Path.GetTempPath(), "outbound.kscript"));
            return output.ToString().Trim();
        }
        finally
        {
            OutboundPolicy.Use(null);
        }
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("::1")]
    [InlineData("fd00::1")]
    [InlineData("fe80::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("64:ff9b::a9fe:a9fe")]
    public void Private_addresses_are_private(string address) => Assert.True(OutboundPolicy.IsPrivate(IPAddress.Parse(address)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("1.1.1.1")]
    [InlineData("2606:4700:4700::1111")]
    public void Public_addresses_are_not(string address) => Assert.False(OutboundPolicy.IsPrivate(IPAddress.Parse(address)));

    [Fact]
    public void A_served_request_cannot_call_a_private_address()
    {
        var ex = Assert.Throws<KScriptException>(() => Run($"echo @api('http://127.0.0.1:{port}/').text", new OutboundPolicy()));
        Assert.Equal("Permission", ex.Type);
        Assert.Contains("127.0.0.1 is an address inside this server's network", ex.Message);
        Assert.Contains("http.outbound.allow", ex.Message);
        var download = Assert.Throws<KScriptException>(() => Run($"@download('http://localhost:{port}/', 'outbound-x.txt')", new OutboundPolicy()));
        Assert.Equal("Permission", download.Type);
    }

    [Fact]
    public void An_allowed_host_can_be_called() =>
        Assert.Equal("inside", Run($"echo @api('http://localhost:{port}/').text", new OutboundPolicy(new[] { "localhost" })));

    [Fact]
    public void A_redirect_to_a_private_address_is_refused()
    {
        var ex = Assert.Throws<KScriptException>(() => Run($"echo @api('http://localhost:{port}/hop').text", new OutboundPolicy(new[] { "localhost" })));
        Assert.Contains("127.0.0.1 is an address inside this server's network", ex.Message);
    }

    [Fact]
    public void Scripts_outside_a_served_request_may_call_anything() =>
        Assert.Equal("inside", Run($"echo @api('http://127.0.0.1:{port}/').text", null));
}

using System.Globalization;

using KScript.Net;
using KScript.Runtime;

namespace KScript.Tests;

public sealed class NetTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "kscript-net-" + Guid.NewGuid().ToString("N"));
    private readonly TestServer server;

    public NetTests()
    {
        Directory.CreateDirectory(dir);
        server = new TestServer((request, body) => request.Url.AbsolutePath switch
        {
            "/json" => (200, "{ \"name\": \"Ann\", \"tags\": [1, 2] }", "application/json"),
            "/echo" => (201, $"{request.HttpMethod} {request.ContentType} {body} {request.Headers["X-Key"]}", "text/plain"),
            "/missing" => (404, "nope", "text/plain"),
            "/slow" => Slow(),
            "/file.txt" => (200, "file body", "text/plain"),
            "/big" => (200, new string('x', 5000), "text/plain"),
            _ => (200, "hello", null),
        });
    }

    private static (int, string, string) Slow()
    {
        Thread.Sleep(3000);
        return (200, "late", null);
    }

    public void Dispose()
    {
        server.Dispose();
        Directory.Delete(dir, recursive: true);
    }

    private string Run(string body, Action<KScriptHost> setup = null)
    {
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        var host = KScriptHost.ForText(output);
        setup?.Invoke(host);
        new Interpreter(host, options: new InterpreterOptions { Timeout = TimeSpan.FromSeconds(20) })
            .RunText("<kscript><import package=\"KScript.Net\" />" + body + "</kscript>", Path.Combine(dir, "net.ks.xml"));
        return output.ToString();
    }

    private KScriptException Fails(string body, Action<KScriptHost> setup = null) => Assert.Throws<KScriptException>(() => Run(body, setup));

    [Theory]
    [InlineData("request.ks.xml")]
    [InlineData("request.kscript")]
    public void ThePublishedPostExampleRunsInBothFormats(string filename)
    {
        var api = KScript.Language.Catalog.LanguageCatalog.Default.GetCommand("api");
        string code = api.Example;
        if (filename.EndsWith(".kscript", StringComparison.Ordinal))
        {
            var converted = KScript.Syntax.Markup.ScriptConverter.Convert(code, "request.ks.xml");
            Assert.Empty(converted.Warnings);
            code = converted.Text;
        }
        var output = new StringWriter { NewLine = "\n" };
        var host = KScriptHost.ForText(output);
        host.Arguments = new[] { server.Url + "/echo" };
        new Interpreter(host).RunText(code, Path.Combine(dir, filename));
        Assert.Equal("201\n", output.ToString());
        var request = Assert.Single(server.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Contains("application/json", request.Headers["Accept"]);
        Assert.Equal("{\"title\":\"Ship it\"}", request.Body);
    }

    [Fact]
    public void Api_reads_text_json_status_and_headers()
    {
        string output = Run(
            $"<let name=\"r\" value=\"@api('{server.Url}/json')\" />" +
            "<echo>{ $r.status } { $r.is_ok } { $r.reason } { $r->convert(from: json).name } { $r->convert(from: json).tags[1] } { $r->header('content-type') } { $r->header('X-None') ?? 'none' }</echo>" +
            "<echo>{ $r.status } { $r.is_ok } { $r.text->count() } { $r.headers['Content-Type'] } { $r.url == $r.url } { $r.text == $r.text } { $r.headers->count() > 0 } { $r.nothing ?? 'n' }</echo>" +
            "<echo>{ $r->check().status } {$r}</echo>");
        Assert.Equal("200 true OK Ann 2 application/json none\n200 true 33 application/json true true true n\n200 { \"name\": \"Ann\", \"tags\": [1, 2] }\n", output);
    }

    [Fact]
    public void Api_sends_methods_headers_and_bodies()
    {
        string output = Run(
            $"<echo>{{ @api('{server.Url}/echo', {{ headers: {{ 'X-Key': 'k' }} }}, post: {{ a: 1 }}).text }}</echo>" +
            $"<echo>{{ @api('{server.Url}/echo', {{ headers: {{ 'user-agent': 'example-app/1.0' }} }}, put: 'plain').text }}</echo>" +
            $"<echo>{{ @api('{server.Url}/echo', {{ headers: {{ 'Content-Type': 'application/x-www-form-urlencoded' }} }}, patch: 'a=1').text }}</echo>" +
            $"<echo>{{ @api('{server.Url}/echo', null).status }}</echo>");
        Assert.Equal("POST application/json {\"a\":1} k\nPUT text/plain; charset=utf-8 plain \nPATCH application/x-www-form-urlencoded a=1 \n201\n", output);
        Assert.Equal(new[] { "kscript", "example-app/1.0", "kscript", "kscript" }, server.Requests.Select(r => r.Headers["User-Agent"]));
    }

    [Fact]
    public void Api_sends_forms_multipart_and_query_values()
    {
        string output = Run(
            $"<echo>{{ @api('{server.Url}/echo', post: {{ grant_type: 'client_credentials', scope: ['a', 'b'] }}, encoding: form).text }}</echo>" +
            $"<echo>{{ @api('{server.Url}/echo?x=1', query: {{ page: 2, tag: ['a b'] }}).url }}</echo>");
        Assert.Equal($"POST application/x-www-form-urlencoded grant_type=client_credentials&scope=a&scope=b \n{server.Url}/echo?x=1&page=2&tag=a%20b\n", output);
        Assert.Equal("/echo?x=1&page=2&tag=a%20b", server.Requests[1].Path);

        Run($"<let name=\"photo\" type=\"base64\" value=\"'aGk='\" /><do>@api('{server.Url}/echo', post: {{ title: 'Cat', photo: $photo, upload: {{ name: 'cat.png', type: 'image/png', bytes: $photo }} }}, encoding: multipart)</do>");
        var multipart = server.Requests[2];
        Assert.StartsWith("multipart/form-data; boundary=", multipart.Headers["Content-Type"]);
        Assert.Contains("name=title", multipart.Body);
        Assert.Contains("Cat", multipart.Body);
        Assert.Contains("filename=cat.png", multipart.Body);
        Assert.Contains("Content-Type: image/png", multipart.Body);
        Assert.Contains("filename=photo", multipart.Body);
        Assert.Contains("encoding: form sends a map", Fails($"<do>@api('{server.Url}/echo', post: 'a=1', encoding: form)</do>").Message);
    }

    [Fact]
    public void Http_log_provider_sends_the_default_user_agent()
    {
        Run($"<log_provider type=\"http\" url=\"{server.Url}/logs\" batch=\"1\" replace=\"yes\" /><log>ready</log>");
        Assert.Equal("kscript", Assert.Single(server.Requests).Headers["User-Agent"]);
    }

    [Fact]
    public void Api_errors_are_typed()
    {
        Assert.Contains("needs an http:// or https:// address", Fails("<do>@api('ftp://x')</do>").Message);
        Assert.Contains("needs an http:// or https:// address", Fails("<do>@api('not a url')</do>").Message);
        var missing = Fails($"<do>@api('{server.Url}/missing')->check()</do>");
        Assert.Equal("Network", missing.Type);
        Assert.Contains("answered 404 Not Found", missing.Message);
        Assert.Equal(404.0, missing.Fields["status"]);
        Assert.Contains("isn't JSON", Fails($"<do>@api('{server.Url}/missing')->convert(from: json)</do>").Message);
        var timeout = Fails($"<do>@api('{server.Url}/slow', options: {{ timeout: 200ms }})</do>");
        Assert.Equal("Timeout", timeout.Type);
        Assert.Contains("didn't answer within 0.2 seconds", timeout.Message);
        Assert.Equal("Network", Fails($"<do>@api('http://localhost:{TestServer.FreePort()}/')</do>").Type);

        // A server that accepts the connection and hangs up without answering.
        var tcp = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        tcp.Start();
        int port = ((System.Net.IPEndPoint)tcp.LocalEndpoint).Port;
        var hangUp = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    using var client = await tcp.AcceptTcpClientAsync();
                    await client.GetStream().ReadAsync(new byte[4096]);
                }
                catch (Exception) { return; }
            }
        });
        try
        {
            Assert.Equal("Network", Fails($"<do>@api('http://127.0.0.1:{port}/')</do>").Type);
        }
        finally
        {
            tcp.Stop();
        }
    }

    [Fact]
    public void ACookieFromOneAnswerIsNotSentOnLaterCalls()
    {
        server.SetCookie = "session=abc; Path=/";
        Run($"<let name=\"r\" value=\"@api('{server.Url}/json')\" /><let name=\"r\" value=\"@api('{server.Url}/json')\" /><let name=\"r\" value=\"@api('{server.Url}/json', {{ headers: {{ Cookie: 'mine=1' }} }})\" />");
        lock (server.Requests)
        {
            Assert.Equal(3, server.Requests.Count);
            Assert.False(server.Requests[0].Headers.ContainsKey("Cookie"));
            Assert.False(server.Requests[1].Headers.ContainsKey("Cookie"));
            Assert.Equal("mine=1", server.Requests[2].Headers["Cookie"]);
        }
    }

    [Fact]
    public void AClientPathIsAddedToTheBaseUrl()
    {
        const string stub = "<let name=\"seen\" value=\"fn(path) => @with_http_stub(fn(request) => { body: $request.url }, fn() => $client($path).text)\" />";
        string Urls(string root, params string[] paths) => Run(
            $"<let name=\"client\" value=\"@http_client('{root}')\" />" + stub
            + string.Concat(paths.Select(path => $"<echo>{{ $seen('{path}') }}</echo>")));

        Assert.Equal("https://api.example.com/v1/users\nhttps://api.example.com/v1/users\nhttps://api.example.com/v1/users/7?full=1\nhttps://api.example.com/v1\n",
            Urls("https://api.example.com/v1", "users", "/users", "users/7?full=1", ""));
        Assert.Equal("https://api.example.com/v1/users\n", Urls("https://api.example.com/v1/", "/users"));
        Assert.Equal("https://api.example.com/users\n", Urls("https://api.example.com", "users"));
        Assert.Equal("https://api.example.com/v1/other.example.com/x\n", Urls("https://api.example.com/v1", "//other.example.com/x"));
        foreach (string path in new[] { "../admin", "../../admin", "users/../../admin", "https://other.example.com/x" })
        {
            var error = Assert.Throws<KScriptException>(() => Urls("https://api.example.com/v1", path));
            Assert.Equal("Argument", error.Type);
            Assert.Contains("must stay under the base URL https://api.example.com/v1/", error.Message);
        }
    }

    [Theory]
    [InlineData("{ timeout: 99999999999999 }", "timeout and retry_delay can be at most 24 days")]
    [InlineData("{ method: 'POST' }", "takes the method and body as one argument")]
    [InlineData("{ headers: { 'Content-Type': 'not a type' } }, post: 'x'", "Content-Type 'not a type' isn't a content type")]
    public void BadRequestOptionsAreRefusedInPlainWords(string options, string message)
    {
        var error = Fails($"<let name=\"r\" value=\"@api('{server.Url}/echo', {options})\" />");
        Assert.Equal("Argument", error.Type);
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void AQueryStringWritesAListOncePerItem()
    {
        Assert.Equal("tag=a&tag=b%20c&page=2 true\n", Run("<let name=\"q\" value=\"@query_string({ tag: ['a', 'b c'], page: 2, none: [] })\" /><echo>{ $q } { @parse_query($q).tag == ['a', 'b c'] }</echo>"));
    }

    [Fact]
    public void Url_helpers()
    {
        Assert.Equal("a%20b%26c a b&c a=1&b=two%20words\n", Run("<echo>{ 'a b&amp;c'->url_encode() } { 'a%20b%26c'->url_decode() } { @query_string({ a: 1, b: 'two words', c: null }) }</echo>"));
    }

    [Fact]
    public void Download_saves_files_and_respects_overwrite_and_the_sandbox()
    {
        Run($"<do>@download('{server.Url}/file.txt', 'out/a.txt')</do>");
        Assert.Equal("file body", File.ReadAllText(Path.Combine(dir, "out", "a.txt")));
        Assert.Equal("kscript", Assert.Single(server.Requests).Headers["User-Agent"]);
        File.WriteAllText(Path.Combine(dir, "keep.txt"), "mine");
        Run($"<do>@download('{server.Url}/file.txt', 'keep.txt', overwrite: false)</do>");
        Assert.Equal("mine", File.ReadAllText(Path.Combine(dir, "keep.txt")));
        Run($"<do>@download('{server.Url}/file.txt', 'keep.txt')</do>");
        Assert.Equal("file body", File.ReadAllText(Path.Combine(dir, "keep.txt")));

        Assert.Contains("answered 404", Fails($"<do>@download('{server.Url}/missing', 'x.txt')</do>").Message);
        Assert.Contains("isn't an http:// or https:// address", Fails("<do>@download('file:///etc/passwd', 'x.txt')</do>").Message);
        Assert.Contains("can't change files", Fails($"<do>@download('{server.Url}/file.txt', 'y.txt')</do>", h => h.CanWriteFiles = false).Message);
        Assert.Contains("is outside", Fails($"<do>@download('{server.Url}/file.txt', '../y.txt')</do>", h => h.FileRoot = dir).Message);
    }

    [Fact]
    public void A_response_larger_than_max_size_is_not_read()
    {
        var big = Fails($"<do>@api('{server.Url}/big', options: {{ max_size: 1000 }})</do>");
        Assert.Equal("Limit", big.Type);
        Assert.Contains("is larger than 1000 bytes", big.Message);
        Assert.Equal("5000", Run($"<echo>{{ @api('{server.Url}/big', options: {{ max_size: 5000 }}).text->count() }}</echo>").Trim());
        Assert.Contains("max_size must be a whole number", Fails($"<do>@api('{server.Url}/big', options: {{ max_size: 0 }})</do>").Message);
    }

    [Fact]
    public void A_download_that_takes_too_long_stops_and_leaves_no_file()
    {
        var slow = Fails($"<do>@download('{server.Url}/slow', 'slow.txt', timeout: 200ms)</do>");
        Assert.Equal("Timeout", slow.Type);
        Assert.Contains("didn't finish downloading within 0.2 seconds", slow.Message);
        Assert.False(File.Exists(Path.Combine(dir, "slow.txt")));
        Assert.False(File.Exists(Path.Combine(dir, "slow.txt.download")));
    }

    [Fact]
    public void Response_values_work_without_a_server()
    {
        var r = new ResponseValue("u", 500, "Oops", "body", new Dictionary<string, object>());
        Assert.False(r.Ok);
        Assert.Equal("response", r.TypeName);
        Assert.False(r.TryCallMethod(null, "nope", out _));
        Assert.Equal("body", r.ToText());
    }
}

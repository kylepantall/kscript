using System.Globalization;

using KScript.Http;
using KScript.Pages;
using KScript.Projects;
using KScript.Runtime;
using Microsoft.AspNetCore.Http;

namespace KScript.Tests;

/// <summary>Uploaded files on ordinary posts, the storage and file methods that save them, and the response helpers around them.</summary>
public class UploadTests
{
    private static async Task<DefaultHttpContext> Multipart(string path, params (string Field, string FileName, string Type, byte[] Bytes)[] files)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent("Ann"), "name");
        foreach (var file in files)
        {
            var part = new ByteArrayContent(file.Bytes);
            part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(file.Type);
            content.Add(part, file.Field, file.FileName);
        }
        byte[] body = await content.ReadAsByteArrayAsync();
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = path;
        context.Request.ContentType = content.Headers.ContentType!.ToString();
        context.Request.Body = new MemoryStream(body);
        context.Request.ContentLength = body.Length;
        return context;
    }

    [Fact]
    public async Task A_page_reads_uploaded_files_from_an_ordinary_form_post()
    {
        using var site = new TempSite(("upload.html", "<p>{$request.form.name} {$request.files.avatar->count()} {$request.files.avatar[0].name} {$request.files.avatar[0].type} {$request.files.avatar[0].size} {$request.files.avatar[0].bytes->decode()} {$request.files.docs[1].name}</p>"));
        var context = await Multipart("/upload",
            ("avatar", "C:\\photos\\me.png", "image/png", "png!"u8.ToArray()),
            ("docs", "a.txt", "text/plain", "a"u8.ToArray()),
            ("docs", "b.txt", "text/plain", "b"u8.ToArray()));
        PageResult page = await PageServer.HandleAsync(new PageSite(site.Root), context.Request);
        Assert.Equal("<p>Ann 1 me.png image/png 4 png! b.txt</p>", page.Body);
    }

    [Fact]
    public async Task Uploads_past_the_limit_are_refused()
    {
        using var site = new TempSite(("upload.html", "<p>{$request.files->count()}</p>"));
        var context = await Multipart("/upload", ("avatar", "big.bin", "application/octet-stream", new byte[2048]));
        PageResult page = await PageServer.HandleAsync(new PageSite(site.Root) { UploadLimit = 1024 }, context.Request);
        Assert.Equal(413, page.Status);
    }

    [Fact]
    public void The_upload_limit_is_read_from_kscript_json()
    {
        Assert.Equal(20L * 1024 * 1024, ProjectConfig.Parse("""{ "http": { "upload_limit": "20MB" } }""", "kscript.json").Http.UploadLimit);
        Assert.Equal(5000L, ProjectConfig.Parse("""{ "http": { "upload_limit": 5000 } }""", "kscript.json").Http.UploadLimit);
        var bad = ProjectConfig.Parse("""{ "http": { "upload_limit": "lots" } }""", "kscript.json");
        Assert.Contains(bad.Warnings, w => w.Contains("http.upload_limit"));
    }

    [Fact]
    public async Task A_controller_takes_files_and_saves_them_with_storage()
    {
        string apps = Path.Combine(Path.GetTempPath(), "kscript-upload-apps-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable(AppFolders.RootVariable, apps);
        try
        {
            using var site = new TempSite(("routes.kscript", """
                import KScript.Http
                import KScript.Storage

                fn store(form, files) {
                  $avatar = $files.avatar->first()
                  $folder = @storage(data, app: 'uploads')
                  $folder->write_bytes("avatars/{ $avatar.name }", $avatar.bytes)
                  $saved = $folder->file("avatars/{ $avatar.name }")
                  return { name: $form.name, size: $saved.size, mime: "{ $saved.mime }", text: $folder->read_bytes("avatars/{ $avatar.name }")->decode() }
                }

                Routes {
                  Post(path: "/avatar", to: @store)
                }
                """));
            var app = new HttpApp(site.Root, null, null);
            var context = await Multipart("/avatar", ("avatar", "me.png", "image/png", "png!"u8.ToArray()));
            PageResult reply = await app.HandleAsync(context.Request);
            Assert.True(reply.Status == 200, reply.Body);
            Assert.Equal("""{"name":"Ann","size":4,"mime":"image/png","text":"png!"}""", reply.Body);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppFolders.RootVariable, null);
            if (Directory.Exists(apps)) Directory.Delete(apps, recursive: true);
        }
    }

    [Fact]
    public void Responses_set_and_clear_cookies_and_redirect_back()
    {
        using var site = new TempSite(("routes.kscript", """
            import KScript.Http

            Routes {
              Get(path: "/theme") {
                return @response('ok')->with_cookie('theme', 'dark mode', expires: 30d)->with_cookie('seen', '1', not http_only, same_site: strict)
              }
              Get(path: "/forget") {
                return @response('ok')->without_cookie('theme')
              }
              Post(path: "/save") {
                return @redirect_back('/form')
              }
            }
            """));
        var app = new HttpApp(site.Root, null, null);
        PageResult theme = app.Handle(new Dictionary<string, object> { ["method"] = "GET", ["path"] = "/theme" });
        Assert.Contains("theme=dark%20mode; Path=/; Max-Age=2592000; HttpOnly; SameSite=Lax", theme.Cookies);
        Assert.Contains("seen=1; Path=/; SameSite=Strict", theme.Cookies);
        PageResult forget = app.Handle(new Dictionary<string, object> { ["method"] = "GET", ["path"] = "/forget" });
        Assert.Contains(forget.Cookies, c => c.StartsWith("theme=; Path=/; Max-Age=0", StringComparison.Ordinal));

        PageResult Back(string referer) => app.Handle(new Dictionary<string, object>
        {
            ["method"] = "POST", ["path"] = "/save",
            ["headers"] = new Dictionary<string, object> { ["host"] = "shop.test", ["referer"] = referer },
        });
        Assert.Equal("/posts/1/edit?tab=2", Back("https://shop.test/posts/1/edit?tab=2").Headers["Location"]);
        Assert.Equal("/form", Back("https://evil.test/phish").Headers["Location"]);
        Assert.Equal("/form", Back("//evil.test/phish").Headers["Location"]);
        Assert.Equal("/form", Back(null).Headers["Location"]);
    }
}

/// <summary>Storage's binary and file methods, file values' methods, and CSV in memory.</summary>
public class StorageFileTests : StorageFixture
{
    [Fact]
    public void Storage_reads_and_writes_bytes_and_moves_and_copies_files()
    {
        string output = Run("""
            <let name="data" value="@storage(data, app: 'Notes')" />
            <do>$data->write_bytes('a.bin', 'hi'->to_base64())</do>
            <echo>{ $data->read_bytes('a.bin')->decode() } { $data->read_bytes('missing.bin') ?? 'none' }</echo>
            <do>$data->copy('a.bin', 'b.bin'); $data->move('a.bin', 'sub/c.bin')</do>
            <echo>{ $data->list(recursive: true) }</echo>
            <let name="file" value="$data->file('sub/c.bin')" />
            <echo>{ $file.name } { $file.size } { $file.mime }</echo>
            <do>$data->copy('b.bin', 'sub/c.bin', overwrite)</do>
            """);
        Assert.Equal("hi none\nb.bin, sub/c.bin\nc.bin 2 application/octet-stream\n", output);
        Assert.Contains("already in the app's data folder", Fails("<do>@storage(data, app: 'Notes')->write('x', '1'); @storage(data, app: 'Notes')->write('y', '2'); @storage(data, app: 'Notes')->copy('x', 'y')</do>").Message);
        Assert.Contains("isn't inside", Fails("<do>@storage(data, app: 'Notes')->move('x', '../y')</do>").Message);
    }

    [Fact]
    public void File_values_hash_read_write_copy_move_and_delete()
    {
        string output = Run("""
            <import package="KScript.IO" />
            <let name="file" value="@file('out/settings.json')->write_text('{ &quot;theme&quot;: &quot;dark&quot; }')" />
            <echo>{ $file.mime } { $file->read_json().theme } { $file->read_bytes().bytes } { $file->sha256()->count() }</echo>
            <let name="copy" value="$file->copy_to('out/copy.json')" />
            <let name="moved" value="$copy->move_to('out/moved.json')" />
            <echo>{ $moved.name } { $copy.exists } { $moved->delete() } { $moved->delete() } { $moved.exists }</echo>
            """);
        Assert.Equal("application/json dark 19 64\nmoved.json false true false false\n", output);
    }

    [Fact]
    public void Csv_reads_and_writes_text_in_memory()
    {
        string output = Run("""
            <type name="Row" fields="name: string, age: int" />
            <let name="rows" value="('name,age' + @char_of(10) + '&quot;Ann, A&quot;,36')->convert(from: csv, as: Row)" />
            <echo>{ $rows->first().name } { $rows->first().age + 1 }</echo>
            <echo>{ ('a,b' + @char_of(10) + '1,2')->convert(from: csv, not header)->map(fn(r) => $r->join('-'))->join(' ') }</echo>
            <echo>{ [{ name: 'Ann', age: 36 }]->convert(to: csv, headers: ['age'])->to_string()->trim() }</echo>
            """);
        Assert.Equal("Ann, A 37\na-b 1-2\n\"age\"\r\n\"36\"\n", output);
    }

    [Fact]
    public void A_document_renders_to_bytes_without_a_file()
    {
        string output = Run("""
            <import package="KScript.Document" />
            <let name="doc" value="@document('# Invoice')" />
            <echo>{ $doc->bytes(as: pdf)->decode()->starts_with('%PDF') } { $doc->bytes(as: html)->decode()->contains('Invoice') } { $doc->bytes(as: docx).bytes > 0 }</echo>
            """);
        Assert.Equal("true true true\n", output);
    }
}

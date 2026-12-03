using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

using KScript.Projects;
using KScript.Queueing;
using KScript.Runtime;

namespace KScript.Tests;

/// <summary>KScript.Mail: @send_mail with each driver, views, queued sends through the worker, and @fake_mail.</summary>
public sealed class MailTests : StorageFixture
{
    private readonly string app = "mail" + Guid.NewGuid().ToString("N").Substring(0, 8);

    public MailTests()
    {
        QueueContext.ForgetProjects();
        Settings("\"from\": { \"address\": \"hello@example.com\", \"name\": \"Shop\" }");
    }

    protected override void OnDispose()
    {
        QueueContext.ForgetProjects();
        MemoryQueueDriver.ResetAll();
    }

    private void Settings(string mail, string extra = "") =>
        FileOf("kscript.json", "{ \"name\": \"" + app + "\", " + extra + "\"config\": { \"mail\": { " + mail + " } } }");

    private (string Out, string Error) Code(string code, string file = "main.kscript")
    {
        FileOf(file, "import KScript.Mail\n" + code);
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        var error = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        var host = new KScriptHost(output, error, new StringReader(string.Empty)) { WorkingDirectory = Project };
        new Interpreter(host).RunFile(Path.Combine(Project, file));
        host.FlushLogs();
        return (output.ToString(), error.ToString());
    }

    [Fact]
    public void A_fake_mailer_keeps_what_was_sent_and_matches_by_address()
    {
        (string output, _) = Code("""
            $mail = @fake_mail()
            @send_mail(to: ['joan@example.com', { email: 'ada@example.com' }], subject: 'Welcome', text: 'Hi', cc: 'boss@example.com')
            @send_mail(to: 'joan@example.com', subject: 'Later', html: '<p>Soon</p>', queue)
            echo "{ $mail->count() } { $mail->count_of('joan@example.com') } { $mail->has_sent('boss@example.com') } { $mail->has_sent('nobody@example.com') }"
            echo "{ $mail->queued()->count() } { $mail->sent('ada@example.com')[0].subject } { $mail->sent()[1].text } { $mail->sent()[0].from }"
            echo $mail->clear()
            """);
        Assert.Equal("2 2 true false\n1 Welcome Soon Shop <hello@example.com>\n2\n", output);
    }

    [Fact]
    public void The_log_driver_writes_the_message_to_the_log()
    {
        (string output, string error) = Code("$m = @send_mail(to: 'joan@example.com', subject: 'Receipt', text: 'Thanks for your order.')\necho $m.is_queued");
        Assert.Equal("false\n", output);
        Assert.Contains("Mail to joan@example.com: Receipt", output + error);
        Assert.Contains("Thanks for your order.", output + error);
    }

    [Fact]
    public void A_view_is_rendered_with_its_data_and_gets_a_text_copy()
    {
        FileOf("views/mail/welcome.html", "<h1>Welcome, { $name }</h1>\n<p>Thanks for joining.</p>\n");
        (string output, _) = Code("""
            @fake_mail()
            $m = @send_mail(to: 'joan@example.com', subject: 'Welcome', view: 'mail/welcome', data: { name: 'Joan' })
            echo $m.html->trim()
            echo '--'
            echo $m.text
            """);
        Assert.Equal("<h1>Welcome, Joan</h1>\n<p>Thanks for joining.</p>\n--\nWelcome, Joan\n\nThanks for joining.\n", output);
    }

    [Fact]
    public void Mistakes_name_what_is_wrong()
    {
        Assert.Contains("There is no mail view 'mail/missing'", Assert.Throws<KScriptException>(() => Code("@send_mail(to: 'a@example.com', subject: 'x', view: 'mail/missing')")).Message);
        Assert.Contains("needs a body: html:, text: or view:", Assert.Throws<KScriptException>(() => Code("@send_mail(to: 'a@example.com', subject: 'x')")).Message);
        Assert.Contains("takes one of html:, text: or view:", Assert.Throws<KScriptException>(() => Code("@send_mail(to: 'a@example.com', subject: 'x', html: '<p>a</p>', text: 'a')")).Message);
        Assert.Contains("isn't an email address", Assert.Throws<KScriptException>(() => SmtpRun("not an address")).Message);
        Settings("\"driver\": \"pigeon\"");
        Assert.Contains("config.mail.driver is 'pigeon'", Assert.Throws<KScriptException>(() => Code("@send_mail(to: 'a@example.com', subject: 'x', text: 'a', from: 'me@example.com')")).Message);
        Settings("\"driver\": \"log\"");
        Assert.Contains("needs a from: address", Assert.Throws<KScriptException>(() => Code("@send_mail(to: 'a@example.com', subject: 'x', text: 'a')")).Message);
    }

    private string SmtpRun(string to)
    {
        Settings("\"driver\": \"smtp\", \"host\": \"127.0.0.1\", \"port\": 1, \"encryption\": \"none\", \"from\": \"hello@example.com\"");
        return Code($"@send_mail(to: '{to}', subject: 'x', text: 'a')").Out;
    }

    [Fact]
    public void Queued_mail_waits_for_the_worker_which_sends_it()
    {
        Settings("\"from\": \"hello@example.com\", \"queue\": \"mail\"", "\"queue\": { \"default\": \"file\" }, ");
        (string output, _) = Code("$m = @send_mail(to: 'joan@example.com', subject: 'Queued', text: 'Later', queue)\necho $m.is_queued");
        Assert.Equal("true\n", output);

        var context = new QueueContext(ProjectConfig.FindAndLoad(Project), Project, null);
        List<QueuedJob> waiting = context.Driver(null).Waiting("mail");
        QueuedJob job = Assert.Single(waiting);
        Assert.Equal("SendMail", job.Job);
        Assert.Equal("package:KScript.Mail", job.File);

        var said = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        var writer = TextWriter.Synchronized(said);
        new Worker(context, new WorkerOptions { StopWhenEmpty = true, Queues = new List<string> { "mail" }, Host = () => new KScriptHost(writer, writer, new StringReader(string.Empty)) }, null)
            .Run(CancellationToken.None);
        Assert.Contains("Mail to joan@example.com: Queued", said.ToString());
        Assert.Empty(context.Driver(null).Waiting("mail"));
    }

    [Fact]
    public void The_smtp_driver_talks_to_a_mail_server()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = new StringBuilder();
        var server = new Thread(() =>
        {
            using TcpClient client = listener.AcceptTcpClient();
            using NetworkStream stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.ASCII);
            var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
            writer.WriteLine("220 test ESMTP");
            bool data = false;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (data)
                {
                    if (line == ".") { data = false; writer.WriteLine("250 queued"); }
                    else received.AppendLine(line);
                    continue;
                }
                received.AppendLine(line);
                string verb = line.Split(' ')[0].ToUpperInvariant();
                if (verb is "EHLO" or "HELO") writer.WriteLine("250 test");
                else if (verb == "DATA") { data = true; writer.WriteLine("354 go"); }
                else if (verb == "QUIT") { writer.WriteLine("221 bye"); break; }
                else writer.WriteLine("250 ok");
            }
        }) { IsBackground = true };
        server.Start();
        try
        {
            Settings($"\"driver\": \"smtp\", \"host\": \"127.0.0.1\", \"port\": {port}, \"encryption\": \"none\", \"from\": \"hello@example.com\"");
            Code("@send_mail(to: 'joan@example.com', subject: 'Over SMTP', text: 'Hello by SMTP')");
            Assert.True(server.Join(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            listener.Stop();
        }
        string text = received.ToString();
        Assert.Contains("RCPT TO:<joan@example.com>", text);
        Assert.Contains("Subject: Over SMTP", text);
        Assert.Contains("Hello by SMTP", text);
    }
}

using KScript.Metadata;
using KScript.Pages;
using KScript.Projects;
using KScript.Queueing;
using KScript.Runtime;

using Message = KScript.Mail.MailMessage;

namespace KScript.Mail
{
    /// <summary>
    /// KScript.Mail: <c>@send_mail(to:, subject:, html:|text:|view:)</c> sends email with the driver config.mail names
    /// (smtp, log or fake), now or, with <c>queue</c>, from <c>kscript worker</c>. <c>@fake_mail()</c> keeps the
    /// mail a test sends so it can check it.
    /// </summary>
    public sealed class MailPackage : KScriptPackage
    {
        public override string Name => "KScript.Mail";

        public override string Description => "Email: @send_mail over SMTP, to the log or to a fake, now or on a queue, with HTML, text or a view, and @fake_mail for tests.";

        /// <summary>The job a queued send is kept as.</summary>
        internal const string SendJob = "SendMail";

        private const string SendParameters = "to, subject: string, (html: string | text: string | view: string)?, data?: map, cc?, bcc?, reply_to?, from?, attachments?: list, queue?: bool";

        protected override void Register(PackageBuilder p)
        {
            PackageJobs.Register(Name, SendJob, (interpreter, fields) =>
                Mailer.Deliver(interpreter, null, MailSettings.For(interpreter.Host, interpreter.Host.WorkingDirectory), Message.FromFields(fields)));

            p.Command("send_mail", SendParameters,
                "Sends an email and returns it as a map. to (and cc and bcc) take an address, a user with an email, or a list of them. The body is html, text, or a view from the views folder (mail/welcome is views/mail/welcome.html or .md) given data as its variables; HTML mail gets a plain-text copy too. from defaults to config.mail.from. attachments are file paths. queue sends it from kscript worker instead of now, on config.mail.queue. config.mail.driver picks how it is sent: smtp, log (the default) or fake.",
                KType.Map, Send,
                "<do>@send_mail(to: 'joan@example.com', subject: 'Welcome', text: 'Thanks for signing up.')</do>");

            foreach (var m in FakeMailer.Methods)
                p.Method(KType.FakeMail, m.Name, m.Params, m.Description, m.Returns, (target, call) =>
                    target is FakeMailer fake && fake.TryCallMethod(call, m.Name, out object result) ? result : throw call.Error($"->{m.Name}() doesn't work on {Values.Describe(target)}.", ErrorTypes.Type));

            p.Command("fake_mail", "", "For tests: from now on in this run, mail is kept instead of sent, queued or not. `$mail->has_sent('joan@example.com')` checks it and `$mail->sent()` lists it.",
                KType.FakeMail, c => FakeMailer.Start(c.Host),
                "<let name=\"mail\" value=\"@fake_mail()\" />\n<do>@send_mail(to: 'joan@example.com', subject: 'Hi', text: 'Hello')</do>\n<echo>{ $mail->has_sent('joan@example.com') }</echo>");

            p.ResultShapes(
                ("@send_mail", "{ to: list<string>, cc: list<string>, bcc: list<string>, from: string, reply_to: string, subject: string, html: string, text: string, view: string, attachments: list<string>, is_queued: bool }"));

            p.Examples(
                ("fake_mail->sent", "<let name=\"mail\" value=\"@fake_mail()\" />\n<do>@send_mail(to: 'joan@example.com', subject: 'Hi', text: 'Hello')</do>\n<echo>{ $mail->sent('joan@example.com')[0].subject }</echo>"),
                ("fake_mail->queued", "<let name=\"mail\" value=\"@fake_mail()\" />\n<do>@send_mail(to: 'joan@example.com', subject: 'Hi', text: 'Hello', queue)</do>\n<echo>{ $mail->queued()->count() } queued</echo>"),
                ("fake_mail->has_sent", "<let name=\"mail\" value=\"@fake_mail()\" />\n<echo>{ $mail->has_sent('joan@example.com') }</echo>"),
                ("fake_mail->count", "<let name=\"mail\" value=\"@fake_mail()\" />\n<echo>{ $mail->count() }</echo>"),
                ("fake_mail->count_of", "<let name=\"mail\" value=\"@fake_mail()\" />\n<do>@send_mail(to: ['joan@example.com', 'ada@example.com'], subject: 'Hi', text: 'Hello')</do>\n<echo>{ $mail->count_of('ada@example.com') }</echo>"),
                ("fake_mail->clear", "<let name=\"mail\" value=\"@fake_mail()\" />\n<echo>{ $mail->clear() }</echo>"));
        }

        private static object Send(CallContext c)
        {
            string directory = c.Module?.Directory ?? c.Host.WorkingDirectory;
            MailSettings settings = MailSettings.For(c.Host, directory);
            Message message = Build(c, settings, directory);
            bool queue = Values.Truthy(c.Arg(11, "queue"));

            if (FakeMailer.Of(c.Host) is FakeMailer fake) return fake.Record(message, queue);
            if (queue)
            {
                PackageJobs.Dispatch(c.Interpreter, c.Module, "KScript.Mail", SendJob, message.ToFields(), settings.Queue);
                return message.ToMap(queued: true);
            }
            Mailer.Deliver(c.Interpreter, c.Module, settings, message);
            return message.ToMap(queued: false);
        }

        private static Message Build(CallContext c, MailSettings settings, string directory)
        {
            var message = new Message
            {
                To = Addresses.Of(c.Arg(0, "to"), "to"),
                Subject = c.Arg(1, "subject") is object subject ? Values.ToStr(subject) : null,
                Cc = Addresses.Of(c.Arg(6, "cc"), "cc"),
                Bcc = Addresses.Of(c.Arg(7, "bcc"), "bcc"),
                ReplyTo = Addresses.Of(c.Arg(8, "reply_to"), "reply_to").FirstOrDefault(),
                From = Addresses.Of(c.Arg(9, "from"), "from").FirstOrDefault() ?? settings.From,
            };
            if (message.To.Count == 0) throw c.Error("@send_mail() needs someone to send to: to: 'joan@example.com', a user, or a list of them.", ErrorTypes.Argument);
            if (string.IsNullOrWhiteSpace(message.Subject)) throw c.Error("@send_mail() needs a subject.", ErrorTypes.Argument);
            if (message.From == null) throw c.Error("@send_mail() needs a from: address, or config.mail.from in kscript.json, such as \"from\": { \"address\": \"hello@example.com\", \"name\": \"Shop\" }.", ErrorTypes.Config);

            object html = c.Arg(2, "html"), text = c.Arg(3, "text"), view = c.Arg(4, "view");
            if (html == null && text == null && view == null) throw c.Error("@send_mail() needs a body: html:, text: or view:.", ErrorTypes.Argument);
            if (view != null)
            {
                message.View = Values.ToStr(view);
                message.Html = RenderView(c, directory, message.View, c.Arg(5, "data") as Dictionary<string, object>);
                message.Text = Message.PlainText(message.Html);
            }
            else if (html != null)
            {
                message.Html = Values.ToStr(html);
                message.Text = Message.PlainText(message.Html);
            }
            else
            {
                message.Text = Values.ToStr(text);
            }

            if (Values.Unwrap(c.Arg(10, "attachments")) is List<object> files)
            {
                foreach (object file in files.Select(Values.Unwrap))
                {
                    string path = file switch
                    {
                        string s => s,
                        IKObject obj when obj.TryGetMember("path", out object p) && p != null => Values.ToStr(p),
                        _ => throw c.Error($"attachments: are file paths, not {Values.Describe(file)}.", ErrorTypes.Argument),
                    };
                    path = Path.GetFullPath(Path.Combine(directory ?? ".", path));
                    if (!File.Exists(path)) throw c.Error($"attachments: there is no file at {path}.", ErrorTypes.FileNotFound);
                    message.Attachments.Add(path);
                }
            }
            return message;
        }

        private static readonly string[] ViewExtensions = { ".html", ".htm", ".md" };

        /// <summary>A view from the project's views folder, rendered with the data as its variables.</summary>
        private static string RenderView(CallContext c, string directory, string name, Dictionary<string, object> data)
        {
            name = (name ?? string.Empty).Replace('\\', '/').Trim().TrimStart('/');
            if (name.Length == 0 || name.Split('/').Any(s => s == ".."))
                throw c.Error($"'{name}' isn't a view name. Views are paths in the views folder, such as mail/welcome.", ErrorTypes.Argument);
            ProjectConfig project = ProjectConfig.FindAndLoad(directory ?? ".");
            string root = project?.SiteRoot ?? directory ?? ".";
            string views = (project?.Http.Views ?? "views").Trim().Trim('/', '\\');
            IEnumerable<string> names = ViewExtensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) ? new[] { name } : ViewExtensions.Select(e => name + e);
            List<string> candidates = (views.Length > 0 ? names.Select(n => views + "/" + n) : Enumerable.Empty<string>()).Concat(names).ToList();
            string file = candidates.FirstOrDefault(f => File.Exists(Path.Combine(root, f)))
                ?? throw c.Error($"There is no mail view '{name}'. Looked for {string.Join(", ", candidates)}. Make one with kscript make mail.", ErrorTypes.FileNotFound);
            PageResult result = PageRenderer.RenderFile(new PageContext(root), file, null, data);
            return result.Body;
        }
    }
}

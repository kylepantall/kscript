using System.Net;
using System.Net.Mail;

using KScript.Runtime;

using Message = KScript.Mail.MailMessage;

namespace KScript.Mail
{
    /// <summary>
    /// The mail section of $config (config.mail in kscript.json, or config.kscript): which driver sends, the SMTP
    /// server, the address mail comes from and the queue queued mail goes on.
    /// </summary>
    internal sealed class MailSettings
    {
        /// <summary>smtp, log (the default: writes each message to the log) or fake (keeps them in memory).</summary>
        public string Driver { get; set; } = "log";
        public string Host { get; set; } = "localhost";
        public int Port { get; set; } = 587;
        public string Username { get; set; }
        public string Password { get; set; }

        /// <summary>tls (STARTTLS, the default) or none.</summary>
        public string Encryption { get; set; } = "tls";
        public string From { get; set; }
        public string Queue { get; set; } = "default";

        public static readonly string[] Drivers = { "smtp", "log", "fake" };

        public static MailSettings For(KScriptHost host, string directory)
        {
            var settings = new MailSettings
            {
                Username = host.EnvironmentVariable("MAIL_USERNAME"),
                Password = host.EnvironmentVariable("MAIL_PASSWORD"),
            };
            if (Get(ConfigValue.For(host, directory).Values, "mail") is not Dictionary<string, object> mail) return settings;
            if (Text(mail, "driver") is string driver)
            {
                driver = driver.Trim().ToLowerInvariant();
                if (!Drivers.Contains(driver)) throw new KScriptException($"config.mail.driver is '{driver}'. Use {string.Join(", ", Drivers)}.", ErrorTypes.Config);
                settings.Driver = driver;
            }
            settings.Host = Text(mail, "host") ?? settings.Host;
            if (Get(mail, "port") is object port)
            {
                if (!int.TryParse(Values.ToStr(port), out int n) || n < 1 || n > 65535) throw new KScriptException($"config.mail.port should be a port number, such as 587, not {Values.ToStr(port)}.", ErrorTypes.Config);
                settings.Port = n;
            }
            settings.Username = Text(mail, "username") ?? settings.Username;
            settings.Password = Text(mail, "password") ?? settings.Password;
            if (Text(mail, "encryption") is string encryption)
            {
                encryption = encryption.Trim().ToLowerInvariant();
                if (encryption is not ("tls" or "none")) throw new KScriptException($"config.mail.encryption is '{encryption}'. Use tls or none.", ErrorTypes.Config);
                settings.Encryption = encryption;
            }
            settings.From = Get(mail, "from") switch
            {
                Dictionary<string, object> from => Text(from, "name") is string name ? $"{name} <{Text(from, "address")}>" : Text(from, "address"),
                object from => Values.ToStr(from),
                null => null,
            };
            settings.Queue = Text(mail, "queue") ?? settings.Queue;
            return settings;
        }

        private static object Get(Dictionary<string, object> map, string key) =>
            map?.FirstOrDefault(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

        private static string Text(Dictionary<string, object> map, string key) => Get(map, key) is object v && Values.ToStr(v) is string s && s.Length > 0 ? s : null;
    }

    /// <summary>Sends a message with the driver the settings name.</summary>
    internal static class Mailer
    {
        public static void Deliver(Interpreter interpreter, Module module, MailSettings settings, Message message)
        {
            switch (settings.Driver)
            {
                case "smtp":
                    Smtp(settings, message);
                    break;
                case "fake":
                    // Sends nothing: the run's fake mailer keeps it, as @fake_mail() would.
                    FakeMailer.Of(interpreter.Host, create: true).Record(message, queued: false);
                    break;
                default:
                    Log(interpreter, module, message);
                    break;
            }
        }

        /// <summary>The log driver: the message, headers and body, as one info line in the mail category.</summary>
        private static void Log(Interpreter interpreter, Module module, Message message)
        {
            var fields = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["to"] = string.Join(", ", message.To),
                ["from"] = message.From,
                ["subject"] = message.Subject,
            };
            if (message.Cc.Count > 0) fields["cc"] = string.Join(", ", message.Cc);
            if (message.Bcc.Count > 0) fields["bcc"] = string.Join(", ", message.Bcc);
            if (message.Attachments.Count > 0) fields["attachments"] = string.Join(", ", message.Attachments.Select(Path.GetFileName));
            fields["body"] = message.Text ?? Message.PlainText(message.Html);
            new LoggerValue(interpreter, module, category: "mail").Log(LogLevel.Info, $"Mail to {string.Join(", ", message.To)}: {message.Subject}", fields);
        }

        private static void Smtp(MailSettings settings, Message message)
        {
            using var mail = new System.Net.Mail.MailMessage { Subject = message.Subject, From = Address(message.From, "from") };
            foreach (string to in message.To) mail.To.Add(Address(to, "to"));
            foreach (string cc in message.Cc) mail.CC.Add(Address(cc, "cc"));
            foreach (string bcc in message.Bcc) mail.Bcc.Add(Address(bcc, "bcc"));
            if (message.ReplyTo != null) mail.ReplyToList.Add(Address(message.ReplyTo, "reply_to"));
            if (message.Html != null)
            {
                mail.Body = message.Html;
                mail.IsBodyHtml = true;
                string text = message.Text ?? Message.PlainText(message.Html);
                mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(text, System.Text.Encoding.UTF8, "text/plain"));
            }
            else
            {
                mail.Body = message.Text ?? string.Empty;
            }
            foreach (string file in message.Attachments)
            {
                if (!File.Exists(file)) throw new KScriptException($"There is no file to attach at {file}.", ErrorTypes.FileNotFound);
                mail.Attachments.Add(new Attachment(file));
            }

            using var client = new SmtpClient(settings.Host, settings.Port) { EnableSsl = settings.Encryption == "tls", DeliveryMethod = SmtpDeliveryMethod.Network };
            if (!string.IsNullOrEmpty(settings.Username)) client.Credentials = new NetworkCredential(settings.Username, settings.Password ?? string.Empty);
            try
            {
                client.Send(mail);
            }
            catch (SmtpException ex)
            {
                throw new KScriptException($"The mail server at {settings.Host}:{settings.Port} didn't take the message: {ex.Message}", ErrorTypes.Network, ex);
            }
            catch (InvalidOperationException ex)
            {
                throw new KScriptException($"The mail couldn't be sent: {ex.Message}", ErrorTypes.Network, ex);
            }
        }

        private static MailAddress Address(string text, string field)
        {
            try
            {
                return new MailAddress(text);
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                throw new KScriptException($"{field}: '{text}' isn't an email address.", ErrorTypes.Validation);
            }
        }
    }
}

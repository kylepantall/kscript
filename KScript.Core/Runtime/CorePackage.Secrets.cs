using KScript.Metadata;

namespace KScript.Runtime
{
    public sealed partial class CorePackage
    {
        /// <summary>@encrypt and @decrypt: values only the app can read, with a key made from KSCRIPT_SECRET.</summary>
        private static void RegisterSecrets(PackageBuilder p)
        {
            p.Command("encrypt", "value",
                "Encrypts a value (text, a number, a map or a list) with the app's secret, KSCRIPT_SECRET, so only the app can read it: a third party's token kept in the database, say. The text is URL-safe. @decrypt() gives the value back.",
                KType.String, c => AppSecret.Encrypt(c.Arg(0)));
            p.Command("decrypt", "text",
                "The value @encrypt() was given. Text that was changed, or encrypted with another KSCRIPT_SECRET, is a Format error.",
                KType.Any, c => AppSecret.Decrypt(c.Str(0)));
            p.Examples(
                ("@encrypt", "<let name=\"secret\" value=\"@encrypt({ token: 'abc' })\" />\n<echo>{ @decrypt($secret).token }</echo>"),
                ("@decrypt", "<echo>{ @decrypt(@encrypt('hello')) }</echo>"));
        }
    }
}

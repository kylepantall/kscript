using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// Names a doc comment points at (<c>@see @welcome</c>, <c>Use @welcome instead.</c>, an example's
    /// <c>@welcome()</c>) are links, as VS Code shows them: Cmd+click on the name (or its @) goes to its declaration,
    /// hovering it shows that function, find references and rename reach it, and the hover of the documented function
    /// shows the name as a link that opens the declaration. Every case runs in each spacing a comment is written with.
    /// </summary>
    public static class DocLinkScenarios
    {
        private const string File = "lib/scratch.kscript";

        /// <summary>The ways a /// line is spaced: a name, then the text from the start of the line to the tag.</summary>
        public static readonly (string Name, string Lead)[] Leads =
        {
            ("one-space", "/// "),
            ("tight", "///"),
            ("wide", "///    "),
            ("tab", "///\t"),
            ("indented", "  /// "),
        };

        /// <summary>The ways the gap after a tag is written.</summary>
        public static readonly (string Name, string Gap)[] Gaps =
        {
            ("one", " "),
            ("many", "   "),
            ("tab", "\t"),
        };

        /// <summary>
        /// greet, documented by <paramref name="docLine"/> (one /// line), then welcome on line 9, and a call to each so
        /// nothing is unused.
        /// </summary>
        private static string Script(string docLine) =>
            "/// Greets someone politely.\n"
            + "/// @param who The person to greet.\n"
            + "/// @example\n"
            + "///   @greet('Kyle')   // Hello, Kyle!\n"
            + docLine + "\n"
            + "fn greet(who: string) => 'Hello, ' + $who + '!'\n"
            + "\n"
            + "/// Says hello to the room.\n"
            + "fn welcome() => 'Welcome, everyone!'\n"
            + "\n"
            + "echo @greet('Kyle')\n"
            + "echo @welcome()\n";

        private const int WelcomeLine = 9;

        private static EditorScenario Case(string id, string text, EditorCheck check) => new EditorScenario(id, File, null, text, check);

        public static IEnumerable<EditorScenario> Cases()
        {
            foreach ((string lead, string leadText) in Leads)
            {
                foreach ((string gap, string gapText) in Gaps)
                {
                    string id = $"doc-link-{lead}-{gap}";
                    string see = leadText + "@see" + gapText;
                    yield return Case($"{id}-clean", Script(see + "@welcome‸"), ReportsNothing());
                    yield return Case($"{id}-cmd-click-name", Script(see + "@wel‸come"), Defines(File, WelcomeLine));
                    yield return Case($"{id}-cmd-click-start", Script(see + "@‸welcome"), Defines(File, WelcomeLine));
                    yield return Case($"{id}-cmd-click-at", Script(see + "‸@welcome"), Defines(File, WelcomeLine));
                    yield return Case($"{id}-hover-name", Script(see + "@wel‸come"), Hovers("@welcome(): string"));
                    yield return Case($"{id}-hover-shows-its-doc", Script(see + "@welc‸ome"), Hovers("Says hello to the room."));
                    yield return Case($"{id}-bare-name", Script(see + "wel‸come"), Defines(File, WelcomeLine));
                    yield return Case($"{id}-second-name", Script(see + "@welcome," + gapText + "@gre‸et"), Defines(File, 6));
                    yield return Case($"{id}-tag-still-explained", Script(leadText + "@s‸ee" + gapText + "@welcome"), Hovers("**@see**"));
                    yield return Case($"{id}-tag-not-a-link", Script(leadText + "@s‸ee" + gapText + "@welcome"), DefinesNothing());
                    yield return Case($"{id}-gap-not-a-link", Script(see.TrimEnd(' ', '\t') + gapText.Substring(0, gapText.Length - 1) + "‸" + gapText.Substring(gapText.Length - 1) + "@welcome"), DefinesNothing());
                    yield return Case($"{id}-deprecated", Script(leadText + "@deprecated" + gapText + "Use @wel‸come instead."), Defines(File, WelcomeLine));
                    yield return Case($"{id}-completes", Script(see + "@wel‸"), ShowsAfterTyping(null, "@welcome"));
                    yield return Case($"{id}-completes-after-at", Script(see + "@‸"), ShowsAfterTyping("@", "@welcome", "@greet"));
                }
            }

            // The hover of the documented function links the name to welcome's line.
            yield return Case("doc-link-hover-of-greet-links-welcome", Script("/// @see @welcome").Replace("echo @greet(", "echo @gr‸eet("),
                All(Hovers("**See also** [@welcome](file://"), Hovers("/lib/scratch.kscript#L9,4)")));
            yield return Case("doc-link-hover-links-bare-see", Script("/// @see welcome").Replace("echo @greet(", "echo @gr‸eet("),
                Hovers("**See also** [welcome](file://"));
            yield return Case("doc-link-hover-links-summary-mention", Script("/// @returns The greeting.").Replace("/// Greets someone politely.", "/// Greets someone, then calls @welcome.").Replace("echo @greet(", "echo @gr‸eet("),
                Hovers("then calls [@welcome](file://"));
            yield return Case("doc-link-summary-mention", Script("/// @returns The greeting.").Replace("/// Greets someone politely.", "/// Greets someone, then calls @wel‸come."),
                Defines(File, WelcomeLine));
            yield return Case("doc-link-hover-links-deprecated", Script("/// @deprecated Use @welcome instead.").Replace("echo @greet(", "echo @gr‸eet("),
                Hovers("Use [@welcome](file://"));
            yield return Case("doc-link-hover-leaves-code-alone", Script("/// Like `@welcome` but polite.").Replace("echo @greet(", "echo @gr‸eet("),
                All(Hovers("Like `@welcome` but polite."), HoverOmits("[@welcome]")));
            yield return Case("doc-link-hover-unknown-name-plain", Script("/// @see @nobody").Replace("echo @greet(", "echo @gr‸eet("),
                All(Hovers("**See also** @nobody"), HoverOmits("[@nobody]")));
            yield return Case("doc-link-hover-web-link-plain", Script("/// @see https://example.com/greetings").Replace("echo @greet(", "echo @gr‸eet("),
                All(Hovers("**See also** https://example.com/greetings"), HoverOmits("](file://")));

            // An example's call is a link too, and so is the documented function's own name in it.
            yield return Case("doc-link-example-call", Script("/// @see @welcome").Replace("///   @greet('Kyle')", "///   @gr‸eet('Kyle')"), Defines(File, 6));
            yield return Case("doc-link-example-other-call", Script("/// @example echo @wel‸come()"), Defines(File, WelcomeLine));

            // @throws names an error type: it links to the error.
            const string Throws = "error PageMissing(status: 404) { code: int }\n\n/// Finds a page.\n/// @throws PageMis‸sing When there is no such page.\nfn find(slug: string) {\n  throw PageMissing(code: 1)\n}\n\necho @find('home')\n";
            yield return Case("doc-link-throws", Throws, Defines(File, 1));
            yield return Case("doc-link-throws-hover-links", Throws.Replace("PageMis‸sing", "PageMissing").Replace("echo @find(", "echo @fi‸nd("),
                Hovers("[`PageMissing`](file://"));

            // Names that are not links.
            yield return Case("doc-link-unknown-name", Script("/// @see @nob‸ody"), All(DefinesNothing(), ReportsNothing()));
            yield return Case("doc-link-email-address", Script("/// Ask kyle@wel‸come.com."), DefinesNothing());
            yield return Case("doc-link-plain-comment", Script("/// @see @welcome").Replace("/// Says hello", "// See @wel‸come. Says hello"), DefinesNothing());
            yield return Case("doc-link-param-name", Script("/// @see @welcome").Replace("@param who", "@param w‸ho"), Hovers("A parameter of greet."));

            // References and rename reach the comment; a mention is not a call.
            yield return Case("doc-link-references", Script("/// @see @welcome").Replace("fn welcome()", "fn wel‸come()"), FindsReferences(3));
            yield return Case("doc-link-rename", Script("/// @see @welcome").Replace("fn welcome()", "fn wel‸come()"), RenameRewrites("greet_all", "/// @see @greet_all"));
            yield return Case("doc-link-rename-bare", Script("/// @see welcome").Replace("fn welcome()", "fn wel‸come()"), RenameRewrites("greet_all", "/// @see greet_all"));
            yield return Case("doc-link-mention-is-not-a-call", Script("/// @see @welcome").Replace("echo @welcome()\n", string.Empty).Replace("fn welcome()", "fn wel‸come()"),
                Reports("KS6002", DiagnosticSeverity.Warning));
            yield return Case("doc-link-not-coloured", Script("/// @see @welcome‸"), TokensDoNotOverlap());

            // A member of an import: @posts.list goes to lib/posts.kscript, and posts to its import, as in code.
            yield return new EditorScenario("doc-link-import-member", "controllers/posts.kscript", "/// GET /posts/{author}\n", "/// GET /posts/{author}\n/// @see @posts.li‸st\n",
                Defines("lib/posts.kscript", 13));
            yield return new EditorScenario("doc-link-import-alias", "controllers/posts.kscript", "/// GET /posts/{author}\n", "/// GET /posts/{author}\n/// @see @po‸sts.list\n",
                Defines("controllers/posts.kscript", 3));
            yield return new EditorScenario("doc-link-import-member-hover", "controllers/posts.kscript", "/// GET /posts/{author}\n", "/// GET /posts/{author}\n/// @see @posts.lis‸t\n",
                Hovers("An author's posts, best ranked first."));

            // XML: <!--- ... --> comments link the same way.
            const string Xml = "<kscript>\n  <!---\n    Doubles a number.\n    @param x The number.\n    @see @tri‸ple\n  -->\n  <fn name=\"double\" params=\"x: int\" value=\"$x * 2\" />\n  <fn name=\"triple\" params=\"x: int\" value=\"$x * 3\" />\n  <echo>{ @double(2) } { @triple(2) }</echo>\n</kscript>\n";
            yield return new EditorScenario("doc-link-xml", "lib/scratch.ks.xml", null, Xml, Defines("lib/scratch.ks.xml", 8));
            yield return new EditorScenario("doc-link-xml-hover", "lib/scratch.ks.xml", null, Xml, Hovers("@triple(x: int)"));
        }
    }
}

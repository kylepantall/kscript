using System.Text;
using System.Text.RegularExpressions;

using KScript.Language.Catalog;
using KScript.Metadata;
using KScript.Runtime;

namespace KScript.Docs
{
    /// <summary>The reference pages, made from the language catalog.</summary>
    public sealed partial class DocsSite
    {
        /// <summary>Value types in the order the reference lists their methods.</summary>
        private static readonly string[] TypeOrder =
        {
            KType.String, KType.Number, KType.Bool, KType.List, KType.Map, KType.Date, KType.Fn, KType.Any, KType.Type,
            KType.File, KType.Config, KType.Logger, KType.Response, KType.Chat, KType.HttpResponse,
        };

        /// <summary>What each receiver's methods page says first: the basic types' from <see cref="BasicTypes"/>, then the packages' own values.</summary>
        private static readonly Dictionary<string, string> TypeDescriptions = BasicTypes.All.Where(t => t.MethodsSummary != null).ToDictionary(t => t.Name, t => t.MethodsSummary)
            .Concat(new Dictionary<string, string>
            {
                [KType.Type] = "A `<type>` declared by a script, such as `Repo`.",
                [KType.File] = "File values, from `@file()`, `@files()` and `@folders()`.",
                [KType.Config] = "`$config`: settings from config files, `.env` files and the environment.",
                [KType.Logger] = "`$log`: structured logging.",
                [KType.Response] = "HTTP responses returned by `@api($url)` in KScript.Net.",
                [KType.Chat] = "Conversations with a language model, from `@chat()`.",
                [KType.HttpResponse] = "Responses made by controllers and middleware: `@response()`, `@view()`, `@redirect()`.",
            }).ToDictionary(kv => kv.Key, kv => kv.Value);

        private static readonly string[] BuiltInNames = PackageRegistry.BuiltIn.Select(b => b.Name).ToArray();

        private static string PackageSlug(string package) => "/reference/" + (package.StartsWith("KScript.", StringComparison.Ordinal) ? package.Substring(8) : package).ToLowerInvariant();

        /// <summary>A type's page. A list type's [] can't go in a page address, so money[] is at /reference/methods/money-list.</summary>
        internal static string TypeSlug(string type) => "/reference/methods/" + type.Replace("[]", "-list", StringComparison.Ordinal);

        internal static string ElementAnchor(ElementInfo e) => "el-" + Html.Slug(e.Name);

        internal static string CommandAnchor(CallableInfo c) => "cmd-" + Html.Slug(c.Name);

        internal static string MethodAnchor(CallableInfo m) => "m-" + Html.Slug(m.Name);

        /// <summary>
        /// A part of a method guide as HTML. Its links to another method, [count](#-count), use the anchor GitHub
        /// gives ## ->count(); on the site they go to that method's entry.
        /// </summary>
        private string GuideHtml(string markdown) =>
            RenderMarkdown(System.Text.RegularExpressions.Regex.Replace(markdown, @"\(#-([a-z0-9_]+)\)", m => $"(#m-{Html.Slug(m.Groups[1].Value)})"), "kscript");

        /// <summary>How an element is written: the package roots are KScript.Routes and KScript.Window.</summary>
        internal static string ElementName(ElementInfo e) =>
            e.Example != null && e.Example.Contains("<KScript." + e.Name, StringComparison.Ordinal) ? "KScript." + e.Name : e.Name;

        /// <summary>Elements that a .kscript file writes another way than <c>name(…)</c>.</summary>
        private static readonly IReadOnlyDictionary<string, string> CodeForms = KScript.Syntax.Grammar.Lexicon.Statements
            .Where(s => s.CodeForm != null).Select(s => (s.Word, s.CodeForm))
            .Concat(new[]
            {
                ("kscript", "a .kscript file"), ("let", "$name = value"), ("set", "$name += value"), ("do", "$name = value; …"),
                ("field", "name: type"), ("case", "value => …"), ("default", "_ => …"),
            })
            .ToDictionary(f => f.Item1, f => f.Item2, StringComparer.Ordinal);

        /// <summary>How an element is written in a .kscript file: <c>break</c>, <c>name = value</c>, <c>KScript.Window</c>.</summary>
        internal static string CodeName(ElementInfo e) => CodeForms.TryGetValue(e.Name, out string form) ? form : e.Name;

        /// <summary>An element's name as code, in both formats: the page shows the reader's.</summary>
        internal static string DualName(ElementInfo e) =>
            Html.Dual($"<code>&lt;{Html.H(ElementName(e))}&gt;</code>", $"<code>{Html.H(CodeName(e))}</code>");

        private IEnumerable<string> PackageNames =>
            Catalog.Packages.Keys.OrderBy(p => p == "KScript.Core" ? 0 : Array.IndexOf(BuiltInNames, p) is int i && i >= 0 ? i : 50).ThenBy(p => p, StringComparer.Ordinal);

        private IEnumerable<string> MethodTypes =>
            Catalog.MemberTypes
                .OrderBy(t => Array.IndexOf(TypeOrder, t) is int i && i >= 0 ? i : 50).ThenBy(t => t, StringComparer.Ordinal);

        // In completion, "any" also means the receiver is unknown. Its reference page lists the methods every value has.
        internal IEnumerable<CallableInfo> ReferenceMethods(string type) =>
            Catalog.MethodsFor(type).Where(m => !m.Planned && (type != KType.Any || m.ReceiverType == KType.Any));

        private static bool CanRun(string package) => package == "KScript.Core" || Playground.Packages.Contains(package);

        private void AddReference()
        {
            var index = new StringBuilder();
            index.Append("<h1>Reference</h1><p class=\"lead\">Every package, element, command, method and variable, as the interpreter and the editor know them. This page is made from the same descriptions that kscript's editor support shows in hover and completion.</p>");
            index.Append("<h2 id=\"packages\">Packages</h2><div class=\"cards\">");
            foreach (string package in PackageNames)
            {
                index.Append($"<a class=\"card\" href=\"{PackageSlug(package)}\"><strong>{Html.H(package)}</strong><span>{Html.Inline(Catalog.Packages[package])}</span></a>");
            }
            index.Append("</div><h2 id=\"methods\">Methods by type</h2><div class=\"cards\">");
            foreach (string type in MethodTypes)
            {
                int count = ReferenceMethods(type).Count();
                int fieldCount = Catalog.FieldsOf(type).Count;
                index.Append($"<a class=\"card\" href=\"{TypeSlug(type)}\"><strong>{Html.H(type)}</strong><span>{(fieldCount > 0 ? $"{fieldCount} field{(fieldCount == 1 ? "" : "s")}, " : "")}{count} method{(count == 1 ? "" : "s")}. {Html.Inline(TypeDescriptions.GetValueOrDefault(type, string.Empty))}</span></a>");
            }
            index.Append("</div><h2 id=\"variables\">Built-in variables</h2><p>Variables that exist without being declared, such as <code>$args</code>: see <a href=\"/reference/variables\">Built-in variables</a>.</p>");
            index.Append("<h2 id=\"more\">Types, models, errors and settings</h2><div class=\"cards\">");
            index.Append("<a class=\"card\" href=\"/reference/types\"><strong>Built-in types</strong><span>string, int, date, email, url, money, duration and every other type you can declare.</span></a>");
            index.Append("<a class=\"card\" href=\"/reference/errors\"><strong>Error types</strong><span>Every error KScript throws, what it extends and the HTTP status it answers with.</span></a>");
            index.Append("<a class=\"card\" href=\"/reference/settings\"><strong>kscript.json settings</strong><span>Every project setting, its type and its default.</span></a>");
            index.Append("<a class=\"card\" href=\"/reference/models\"><strong>Models and mixins</strong><span>Every built-in mixin, such as Timestamps, SoftDeletes and Ownable, and every option a model takes.</span></a>");
            index.Append("<a class=\"card\" href=\"/reference/directives\"><strong>Page directives</strong><span>Every @ directive for live pages and components, such as @on-click and @bind, with handler shorthands, modifiers and the fields of $event.</span></a>");
            index.Append("<a class=\"card\" href=\"/reference/editor\"><strong>VS Code</strong><span>Every command and setting of the KScript extension for VS Code, with their keys and defaults.</span></a>");
            index.Append("<a class=\"card\" href=\"/reference/environment\"><strong>Environment variables</strong><span>Every environment variable kscript reads, such as KSCRIPT_ENV and KSCRIPT_SECRET, with defaults and examples.</span></a>");
            index.Append("<a class=\"card\" href=\"/reference/index\"><strong>A to Z</strong><span>Everything built in, in one list: statements and their options, commands, methods, types and settings.</span></a>");
            index.Append("</div>");
            var indexPage = new DocPage { Path = "/reference", Title = "Reference", NavTitle = "Overview", Section = "Reference", Description = "Every package, element, command, method and variable.", Body = index.ToString() };
            indexPage.Toc.Add((2, "packages", "Packages"));
            indexPage.Toc.Add((2, "methods", "Methods by type"));
            indexPage.Toc.Add((2, "variables", "Built-in variables"));
            indexPage.Toc.Add((2, "more", "Types, models, errors and settings"));
            Add(indexPage);

            foreach (string package in PackageNames) AddPackagePage(package);
            foreach (string type in MethodTypes) AddTypePage(type);
            AddVariablesPage();
        }

        private void AddPackagePage(string package)
        {
            var elements = Catalog.Elements.Where(e => e.Package == package).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var commands = Catalog.Commands.Where(c => c.Package == package).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var methods = Catalog.Methods.Where(m => m.Package == package).ToList();
            var variables = Catalog.BuiltInVariables.Where(v => (Catalog.PackageOfVariable(v.Key) ?? "KScript.Core") == package).OrderBy(v => v.Key).ToList();

            string path = PackageSlug(package);
            var page = new DocPage { Path = path, Title = package, Section = "Reference", Description = Catalog.Packages[package], Body = string.Empty };
            var sb = new StringBuilder();
            sb.Append($"<h1>{Html.H(package)}</h1><p class=\"lead\">{Html.Inline(Catalog.Packages[package])}</p>");
            if (package == "KScript.Core")
            {
                sb.Append("<p>KScript.Core is the language itself. Every script and page has it, so there is nothing to import.</p>");
            }
            else
            {
                string root = elements.Select(ElementName).FirstOrDefault(n => n.StartsWith("KScript.", StringComparison.Ordinal));
                sb.Append("<p>Import it at the top of a script:</p>");
                sb.Append(Html.Code($"<import package=\"{package}\" />", "xml"));
                if (root != null) sb.Append(Html.Dual($"<p>A file whose root element is <code>&lt;{Html.H(root)}&gt;</code> imports it for you.</p>",
                    $"<p>A .kscript file names a package only in its import: write <code>{Html.H(root.Substring(8))} {{ }}</code>, never <code>{Html.H(root)} {{ }}</code>.</p>"));
                var brings = Catalog.WithRequired(package).Skip(1).ToList();
                if (brings.Count > 0) sb.Append($"<p>It brings {string.Join(", ", brings.Select(b => $"<a href=\"{PackageSlug(b)}\">{Html.H(b)}</a>"))} with it.</p>");
                if (!CanRun(package) && Playground.Unavailable.TryGetValue(package, out string why))
                    sb.Append($"<p class=\"note\">{Html.H(package)} {Html.H(why)}, so its examples can't run inside the docs. Copy one into a <code>.ks.xml</code> file and run it with <code>kscript</code>.</p>");
            }

            sb.Append("<div class=\"summary\">");
            if (elements.Count > 0) sb.Append($"<a href=\"#elements\">{elements.Count} {Html.Dual("element" + (elements.Count == 1 ? "" : "s"), "statement" + (elements.Count == 1 ? "" : "s"))}</a>");
            if (commands.Count > 0) sb.Append($"<a href=\"#commands\">{commands.Count} command{(commands.Count == 1 ? "" : "s")}</a>");
            if (methods.Count > 0) sb.Append($"<a href=\"#methods\">{methods.Count} method{(methods.Count == 1 ? "" : "s")}</a>");
            if (variables.Count > 0) sb.Append($"<a href=\"#variables\">{variables.Count} variable{(variables.Count == 1 ? "" : "s")}</a>");
            sb.Append("</div>");

            if (elements.Count > 0)
            {
                sb.Append($"<h2 id=\"elements\">{Html.Dual("Elements", "Statements")}</h2>");
                page.Toc.Add((2, "elements", "Elements"));
                page.TocCode["elements"] = "Statements";
                foreach (ElementInfo e in elements)
                {
                    sb.Append(ElementEntry(e, path));
                    page.Toc.Add((3, ElementAnchor(e), "<" + ElementName(e) + ">"));
                    page.TocCode[ElementAnchor(e)] = CodeName(e);
                }
            }
            if (commands.Count > 0)
            {
                sb.Append("<h2 id=\"commands\">Commands</h2><p>Commands are called with <code>@</code>, in any expression: <code>@name(arguments)</code>.</p>");
                page.Toc.Add((2, "commands", "Commands"));
                foreach (CallableInfo c in commands)
                {
                    sb.Append(CallableEntry(c, path));
                    page.Toc.Add((3, CommandAnchor(c), "@" + c.Name));
                }
            }
            if (methods.Count > 0)
            {
                sb.Append("<h2 id=\"methods\">Methods</h2>");
                page.Toc.Add((2, "methods", "Methods"));
                foreach (var group in methods.GroupBy(m => m.ReceiverType).OrderBy(g => Array.IndexOf(TypeOrder, g.Key) is int i && i >= 0 ? i : 50))
                {
                    sb.Append($"<p>On <a href=\"{TypeSlug(group.Key)}\">{Html.H(group.Key)}</a> values: ");
                    sb.Append(string.Join(", ", group.Select(m => m.Deprecated != null
                        ? $"<a href=\"{TypeSlug(group.Key)}#{MethodAnchor(m)}\" title=\"Deprecated\"><del><code>-&gt;{Html.H(m.Name)}()</code></del></a>"
                        : $"<a href=\"{TypeSlug(group.Key)}#{MethodAnchor(m)}\"><code>-&gt;{Html.H(m.Name)}()</code></a>")));
                    sb.Append("</p>");
                }
            }
            if (variables.Count > 0)
            {
                sb.Append("<h2 id=\"variables\">Variables</h2>");
                page.Toc.Add((2, "variables", "Variables"));
                sb.Append(VariablesTable(variables));
            }
            var declared = PackageDeclarations().Where(d => d.Package == package).ToList();
            if (declared.Count > 0 || package == "KScript.Data")
            {
                sb.Append("<h2 id=\"models\">Models and mixins</h2>");
                page.Toc.Add((2, "models", "Models and mixins"));
                if (declared.Count > 0)
                {
                    sb.Append($"<p>{Html.H(package)} ships these, written in KScript:</p><ul>");
                    foreach (PackageDeclaration d in declared)
                        sb.Append($"<li><a href=\"{ModelsPath}#{d.Anchor}\"><code>{Html.H(d.Name)}</code></a>, a {d.What}: {Html.Inline(Shorten(Summary(d.Element)))}</li>");
                    sb.Append("</ul>");
                }
                sb.Append($"<p>Every option a model takes and every built-in mixin: <a href=\"{ModelsPath}\">Models and mixins</a>.</p>");
            }
            page.Body = sb.ToString();
            Add(page);
        }

        private void AddTypePage(string type)
        {
            var methods = ReferenceMethods(type).ToList();
            string path = TypeSlug(type);
            var sb = new StringBuilder();
            sb.Append($"<h1>{Html.H(type)} fields and methods</h1>");
            if (TypeDescriptions.TryGetValue(type, out string description)) sb.Append($"<p class=\"lead\">{Html.Inline(description)}</p>");
            if (MethodGuide.For(type) is MethodGuide intro && intro.Intro.Length > 0) sb.Append(GuideHtml(intro.Intro));
            sb.Append("<p>A field is a plain fact about the value, read with a dot and no brackets: <code>$value.name</code>. A method takes arguments or does work, and is called with <code>-&gt;</code>: <code>$value-&gt;name(arguments)</code>, or with the value piped in: <code>$value |&gt; name(arguments)</code>.</p>");
            var fields = Catalog.FieldsOf(type);
            if (fields.Count > 0)
            {
                sb.Append("<h2 id=\"fields\">Fields</h2><div class=\"table\"><table><thead><tr><th>Field</th><th>Type</th><th>Description</th></tr></thead><tbody>");
                foreach (var f in fields.Values.OrderBy(f => f.Name, StringComparer.Ordinal))
                {
                    sb.Append($"<tr id=\"field-{Html.Slug(f.Name)}\"><td><code>.{Html.H(f.Name)}</code></td><td>{TypeLink(f.Type)}</td><td>{Html.Inline(f.Description)}</td></tr>");
                    Search.Add(new SearchEntry { Title = type + "." + f.Name, Url = path + "#field-" + Html.Slug(f.Name), Section = f.Package ?? "KScript.Core", Kind = "field", Text = Shorten(Html.Text(Html.Inline(f.Description))) });
                }
                sb.Append("</tbody></table></div>");
            }
            var page = new DocPage { Path = path, Title = type + " methods", NavTitle = type, Section = "Methods by type", Description = description ?? $"Methods of {type} values." };
            if (fields.Count > 0) page.Toc.Add((2, "fields", "Fields"));
            foreach (var group in methods.Where(m => m.ReceiverType == type).GroupBy(m => m.Package).OrderBy(g => g.Key == "KScript.Core" ? 0 : 1))
            {
                string id = "from-" + Html.Slug(group.Key);
                sb.Append($"<h2 id=\"{id}\">From {Html.H(group.Key)}</h2>");
                if (group.Key != "KScript.Core") sb.Append($"<p>These need {Html.Dual($"<code>&lt;import package=\"{Html.H(group.Key)}\" /&gt;</code>", $"<code>import {Html.H(group.Key)}</code>")}. See <a href=\"{PackageSlug(group.Key)}\">{Html.H(group.Key)}</a>.</p>");
                page.Toc.Add((2, id, "From " + group.Key));
                foreach (CallableInfo m in group.OrderBy(m => m.Name, StringComparer.Ordinal))
                {
                    sb.Append(CallableEntry(m, path));
                    page.Toc.Add((3, MethodAnchor(m), "->" + m.Name));
                }
            }
            foreach (var group in methods.Where(m => m.ReceiverType != type).GroupBy(m => m.ReceiverType).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                string id = "inherited-" + Html.Slug(group.Key);
                string heading = "Methods from " + group.Key;
                page.Toc.Add((2, id, heading));
                sb.Append($"<h2 id=\"{id}\">{Html.H(heading)}</h2><ul>");
                foreach (CallableInfo method in group.OrderBy(m => m.Name, StringComparer.Ordinal))
                {
                    string label = Html.H(method.Labels.First());
                    if (method.Deprecated != null) label = $"<del>{label}</del>";
                    sb.Append($"<li><a href=\"{TypeSlug(group.Key)}#{MethodAnchor(method)}\"><code>{label}</code></a></li>");
                }
                sb.Append("</ul>");
            }
            page.Body = sb.ToString();
            Add(page);
        }

        private void AddVariablesPage()
        {
            var sb = new StringBuilder();
            sb.Append("<h1>Built-in variables</h1><p class=\"lead\">Variables every script or page has without declaring them. Some come with a package, and exist once it is imported.</p>");
            sb.Append(VariablesTable(Catalog.BuiltInVariables.OrderBy(v => Catalog.PackageOfVariable(v.Key) ?? string.Empty).ThenBy(v => v.Key).ToList(), withPackage: true));
            var page = new DocPage { Path = "/reference/variables", Title = "Built-in variables", NavTitle = "Variables", Section = "Reference", Description = "Variables that exist without being declared, such as $args.", Body = sb.ToString() };
            Add(page);
        }

        private string VariablesTable(List<KeyValuePair<string, (string Type, string Description)>> variables, bool withPackage = false)
        {
            var sb = new StringBuilder();
            sb.Append("<div class=\"table\"><table><thead><tr><th>Variable</th><th>Type</th>");
            if (withPackage) sb.Append("<th>Package</th>");
            sb.Append("<th>Description</th></tr></thead><tbody>");
            foreach (var v in variables)
            {
                string package = Catalog.PackageOfVariable(v.Key) ?? "KScript.Core";
                string id = "var-" + Html.Slug(v.Key);
                sb.Append($"<tr id=\"{id}\"><td><code>${Html.H(v.Key)}</code></td><td>{TypeLink(v.Value.Type)}</td>");
                if (withPackage) sb.Append($"<td><a href=\"{PackageSlug(package)}\">{Html.H(package)}</a></td>");
                sb.Append($"<td>{Html.Inline(v.Value.Description)}</td></tr>");
                if (withPackage)
                    Search.Add(new SearchEntry { Title = "$" + v.Key, Url = "/reference/variables#" + id, Section = package, Kind = "variable", Text = Shorten(Html.Text(Html.Inline(v.Value.Description))) });
            }
            sb.Append("</tbody></table></div>");
            return sb.ToString();
        }

        private string TypeLink(string type)
        {
            if (string.IsNullOrEmpty(type) || type == KType.Any) return "<span class=\"type\">any</span>";
            bool hasPage = Catalog.MemberTypes.Contains(type);
            return hasPage ? $"<a class=\"type\" href=\"{TypeSlug(type)}\">{Html.H(type)}</a>" : $"<span class=\"type\">{Html.H(type)}</span>";
        }

        private string ElementEntry(ElementInfo e, string path)
        {
            string name = ElementName(e);
            string anchor = ElementAnchor(e);
            var sb = new StringBuilder();
            string deprecatedClass = e.Deprecated != null ? " deprecated" : string.Empty;
            string shown = DualName(e);
            string codeHelp = CodeStatementHelp.For(e.Name);
            sb.Append($"<section class=\"entry{deprecatedClass}\" id=\"{anchor}\"><h3 class=\"sig\"><a class=\"anchor\" href=\"#{anchor}\">#</a>{(e.Deprecated != null ? "<del>" + shown + "</del>" + DeprecatedBadge : shown)}</h3>");
            sb.Append(DeprecationNote(e.Deprecated));
            sb.Append(codeHelp == null ? $"<div class=\"desc\">{Describe(e.Description)}</div>"
                : $"<div class=\"desc f-xml\">{Describe(e.Description)}</div><div class=\"desc f-ks\">{Html.Inline(codeHelp)}</div>");

            var facts = new List<string>();
            facts.Add(e.Content switch
            {
                ContentKind.Empty => Html.Dual("Self-closing.", "A statement on its own."),
                ContentKind.Statements => Html.Dual("Holds statements.", "Holds statements in <code>{ }</code>."),
                ContentKind.Template => "Holds text with <code>{ }</code> values.",
                ContentKind.Expression => "Its text is one expression.",
                ContentKind.AssignmentStatements => "Its text is assignments separated by <code>;</code>.",
                _ => "Holds HTML and KScript elements.",
            });
            if (e.Context == ElementContext.Page) facts.Add("Pages only.");
            else if (e.Context == ElementContext.Script) facts.Add("Scripts only.");
            if (e.MustBeInside?.Count > 0) facts.Add($"Goes inside {string.Join(" or ", e.MustBeInside.Select(TagName))}.");
            if (e.MustFollow?.Count > 0) facts.Add($"Follows {string.Join(" or ", e.MustFollow.Select(TagName))}.");
            if (e.StepsOnly) facts.Add($"Holds only {string.Join(", ", ContentRules.StepsOf(e, Catalog.Elements).Select(TagName))}.");
            if (e.IsLoop) facts.Add(Html.Dual("A loop: <code>&lt;break /&gt;</code> and <code>&lt;continue /&gt;</code> work inside.", "A loop: <code>break</code> and <code>continue</code> work inside."));
            if (e.AllowsExtraAttributes) facts.Add(Html.Dual($"Other attributes {e.ExtraAttributesDo}.", $"Other options {e.ExtraAttributesDo}."));
            sb.Append($"<p class=\"facts{(codeHelp == null ? string.Empty : " f-xml")}\">{string.Join(" ", facts)}</p>");

            void AppendOptions(IEnumerable<AttributeInfo> options, string formatClass, string label)
            {
                var attributes = options.ToList();
                if (attributes.Count == 0) return;
                // A type's options each suit records, refinements or both, so the table says which (TypeOptions).
                bool kinds = attributes.Any(a => a.For != TypeKinds.Any);
                sb.Append($"<div class=\"table{formatClass}\"><table class=\"params\"><thead><tr><th>{label}</th><th>Value</th>{(kinds ? "<th>For</th>" : "")}<th>Description</th></tr></thead><tbody>");
                foreach (AttributeInfo a in attributes)
                {
                    string value = a.Kind == AttributeKind.Enum && a.Type != null ? $"<code>{Html.BreakAtBars(Html.H(a.Type))}</code>" : a.Options.Count > 0 ? string.Join(" | ", a.Options.Select(o => $"<code>{Html.H(o)}</code>")) : a.ValueHint != null ? Html.Inline(a.ValueHint) : KindName(a);
                    string attrName = a.Deprecated != null ? $"<del><code>{Html.H(a.Name)}</code></del>{DeprecatedBadge}" : $"<code>{Html.H(a.Name)}</code>";
                    string forCell = kinds ? $"<td>{Html.H(TypeOptions.Describe(a.For))}</td>" : string.Empty;
                    sb.Append($"<tr{(a.Deprecated != null ? " class=\"deprecated\"" : "")}><td>{attrName}{(a.Required ? " <span class=\"req\">required</span>" : "")}</td><td>{value}</td>{forCell}<td>{DeprecationNote(a.Deprecated)}{Describe(a.Description)}</td></tr>");
                }
                sb.Append("</tbody></table></div>");
            }
            if (codeHelp == null)
                AppendOptions(e.Attributes, string.Empty, Html.Dual("Attribute", "Option"));
            else
            {
                AppendOptions(e.Attributes, " f-xml", "Attribute");
                AppendOptions(CodeStatementHelp.Options(e), " f-ks", "Option");
            }
            if (e.Example != null) sb.Append(Example("<" + e.Name + ">", e.Example, e.Package));
            sb.Append("</section>");

            Search.Add(new SearchEntry { Title = "<" + name + ">", CodeTitle = CodeName(e), Url = path + "#" + anchor, Section = e.Package, Kind = "element", Text = Shorten((e.Deprecated != null ? "Deprecated. " : "") + Html.Text(Html.Inline(e.Description))) });
            return sb.ToString();
        }

        private static readonly Regex ElementMention = new Regex(@"<(/?)([A-Za-z][\w.-]*)((?:\s+[\w-]+(?:=""[^""]*"")?)*)\s*/?>", RegexOptions.Compiled);

        /// <summary>
        /// A catalog description, in both formats when it names elements: "A branch of &lt;match&gt;" reads "A branch of
        /// match" in the .kscript format.
        /// </summary>
        private string Describe(string markdown)
        {
            if (string.IsNullOrEmpty(markdown)) return Html.Inline(markdown);
            string code = ElementMention.Replace(markdown, m =>
                m.Groups[1].Value.Length == 0 && Catalog.GetElement(m.Groups[2].Value) is ElementInfo e
                    && m.Groups[3].Value.Trim().Length == 0 ? CodeName(e) : m.Value);
            return Html.Dual(Html.Inline(markdown), Html.Inline(code));
        }

        /// <summary>An element named by another one (goes inside, follows), in both formats.</summary>
        private string TagName(string name) =>
            Catalog.GetElement(name) is ElementInfo e ? DualName(e) : Html.Dual($"<code>&lt;{Html.H(name)}&gt;</code>", $"<code>{Html.H(name)}</code>");

        /// <summary>An attribute's kind in words; a list of names (<c>values: [member, admin]</c>) is a list, not one string.</summary>
        internal static string KindName(AttributeInfo a) =>
            a.IsNameList && a.Kind == AttributeKind.Text ? "a list of names: <code>[a, b]</code>" : KindName(a.Kind);

        internal static string KindName(AttributeKind kind) => kind switch
        {
            AttributeKind.Expression => "expression",
            AttributeKind.ExpressionList => "expressions, comma separated",
            AttributeKind.Template => "a <code>string</code> with <code>{ }</code>",
            AttributeKind.DeclareVariable => "a new variable's name",
            AttributeKind.DeclareVariables => "new variable names",
            AttributeKind.VariableReference => "a variable's name",
            AttributeKind.Parameters => "parameters",
            AttributeKind.DeclareFunction => "a function name",
            AttributeKind.FunctionReference => "a function: <code>@name</code>",
            AttributeKind.FunctionReferences => "a list of functions: <code>[a, b]</code>",
            AttributeKind.Path => "a file path",
            AttributeKind.Selector => "a CSS selector",
            AttributeKind.Enum => "one of a set of words",
            AttributeKind.Bool => "<code>true</code> or <code>false</code>",
            AttributeKind.Statements => "statements",
            AttributeKind.TypeName => "a type",
            AttributeKind.Fields => "fields",
            AttributeKind.ErrorType => "an error type",
            _ => "a <code>string</code>",
        };

        private string CallableEntry(CallableInfo c, string path)
        {
            bool method = c.Kind == CallableKind.Method;
            string anchor = method ? MethodAnchor(c) : CommandAnchor(c);
            var sb = new StringBuilder();
            sb.Append($"<section class=\"entry{(c.Deprecated != null ? " deprecated" : "")}\" id=\"{anchor}\"><h3 class=\"sig\"><a class=\"anchor\" href=\"#{anchor}\">#</a>");
            foreach (Signature s in c.Signatures)
            {
                string receiver = method ? $"<span class=\"recv\">{Html.H(c.ReceiverType)}</span>" : string.Empty;
                string parameters = string.Join(", ", s.Parameters.Select(p => p.Deprecated != null
                    ? $"<del class=\"param\" title=\"Deprecated\">{Html.H(p.Label)}</del>"
                    : p.Fields.Count > 0 ? $"<a class=\"param\" href=\"#{anchor}-{Html.Slug(p.Name)}\">{Html.H(p.Label)}</a>"
                    : $"<span class=\"param\">{Html.H(p.Label)}</span>"));
                string signature = $"<code>{receiver}{Html.H(c.Prefix)}<span class=\"name\">{Html.H(c.Name)}</span>({parameters})</code>";
                sb.Append(c.Deprecated != null ? "<del>" + signature + "</del>" : signature);
            }
            if (c.Deprecated != null) sb.Append(DeprecatedBadge);
            if (c.ReturnType != null && c.ReturnType != KType.Null) sb.Append($" <span class=\"returns\">→ {TypeLink(c.ReturnType)}</span>");
            if (method && c.Package != "KScript.Core") sb.Append($" <a class=\"badge\" href=\"{PackageSlug(c.Package)}\">{Html.H(c.Package)}</a>");
            sb.Append("</h3>");
            sb.Append(DeprecationNote(c.Deprecated));
            sb.Append($"<div class=\"desc\">{Describe(c.Description)}</div>");
            if (method && MethodGuide.For(c.ReceiverType)?.Sections.GetValueOrDefault(c.Name) is string guide)
                sb.Append($"<div class=\"guide\">{GuideHtml(guide)}</div>");

            var parametersList = c.Signatures.SelectMany(s => s.Parameters).GroupBy(p => p.Name).Select(g => g.First()).ToList();
            // Parameters only get a table when there is more to say than the signature shows: a type, the values
            // allowed, or a description.
            bool detailed = parametersList.Any(p => p.Type != null || p.Fields.Count > 0 || p.Values.Count > 0 || !string.IsNullOrEmpty(p.Description) || p.Deprecated != null);
            if (detailed)
            {
                sb.Append("<div class=\"table\"><table class=\"params\"><thead><tr><th>Parameter</th><th>Takes</th></tr></thead><tbody>");
                foreach (ParameterInfo p in parametersList)
                {
                    string takes = p.Values.Count > 0 ? $"one of these words: <code>{Html.H(WordUnion.Write(p.Values))}</code>"
                        : p.IsFlag ? $"a flag: <code>{Html.H(p.Name)}</code> or <code>not {Html.H(p.Name)}</code>"
                        : p.Type != null ? TypeLink(p.Type) : "any value";
                    if (p.Variadic) takes += ", any number of them";
                    string notes = p.Optional ? " <span class=\"opt\">optional</span>" : p.Variadic ? string.Empty : " <span class=\"req\">required</span>";
                    if (!string.IsNullOrEmpty(p.Description)) takes += ". " + Describe(p.Description);
                    string paramName = p.Deprecated != null ? $"<del><code>{Html.H(p.Name)}</code></del>{DeprecatedBadge}" : $"<code>{Html.H(p.Name)}</code>";
                    sb.Append($"<tr{(p.Deprecated != null ? " class=\"deprecated\"" : "")}><td>{paramName}{notes}</td><td>{DeprecationNote(p.Deprecated)}{takes}</td></tr>");
                }
                sb.Append("</tbody></table></div>");
            }
            foreach (var parameter in parametersList.Where(p => p.Fields.Count > 0))
                WriteMapFields(sb, parameter, parameter.Name, anchor + "-" + Html.Slug(parameter.Name));
            if (parametersList.Count > 1)
            {
                sb.Append($"<p class=\"hint\">Arguments can be named: <code>{Html.H(c.Prefix + c.Name)}({Html.H(string.Join(", ", parametersList.Skip(1).Take(2).Select(p => p.Name + ": …").Prepend("…")))})</code>.</p>");
            }
            if (c.Example != null) sb.Append(Example(method ? c.ReceiverType + "->" + c.Name : "@" + c.Name, c.Example, c.Package));
            sb.Append("</section>");

            string title = method ? $"{c.ReceiverType}->{c.Name}()" : $"@{c.Name}()";
            Search.Add(new SearchEntry { Title = title, Url = path + "#" + anchor, Section = c.Package, Kind = method ? "method" : "command", Text = Shorten((c.Deprecated != null ? "Deprecated. " : "") + Html.Text(Html.Inline(c.Description))) });
            return sb.ToString();
        }

        private const string DeprecatedBadge = " <span class=\"badge deprecated-badge\">deprecated</span>";

        private void WriteMapFields(StringBuilder sb, ParameterInfo parameter, string name, string anchor)
        {
            sb.Append($"<h4 id=\"{anchor}\"><a class=\"anchor\" href=\"#{anchor}\">#</a><code>{Html.H(name)}</code> fields</h4>");
            sb.Append("<div class=\"table\"><table class=\"params\"><thead><tr><th>Field</th><th>Type</th><th>Default</th><th>Description</th><th>Example value</th></tr></thead><tbody>");
            foreach (var field in parameter.Fields)
            {
                string id = anchor + "-" + Html.Slug(field.Name);
                string required = field.Optional ? string.Empty : " <span class=\"req\">required</span>";
                string value = field.DefaultValue == null ? "—" : $"<code>{Html.H(field.DefaultValue)}</code>";
                string example = field.Example == null ? "—" : $"<code>{Html.H(field.Example)}</code>";
                sb.Append($"<tr id=\"{id}-field\"><td><a href=\"#{id}{(field.Fields.Count > 0 ? string.Empty : "-field")}\"><code>{Html.H(field.Name)}</code></a>{required}</td><td>{TypeLink(field.Type)}</td><td>{value}</td><td>{Describe(field.Description)}</td><td>{example}</td></tr>");
            }
            sb.Append("</tbody></table></div>");
            foreach (var field in parameter.Fields.Where(f => f.Fields.Count > 0))
                WriteMapFields(sb, field, name + "." + field.Name, anchor + "-" + Html.Slug(field.Name));
        }

        /// <summary>Why something is deprecated and what to use instead, or nothing.</summary>
        internal static string DeprecationNote(Deprecation d)
        {
            if (d == null) return string.Empty;
            string text = d.Message.Length > 0 ? Html.Inline(d.Message.EndsWith(".", StringComparison.Ordinal) ? d.Message : d.Message + ".") : string.Empty;
            if (d.Replacement != null) text += (text.Length > 0 ? " " : "") + $"Use <code>{Html.H(d.Replacement)}</code> instead.";
            return $"<p class=\"deprecation\"><strong>Deprecated.</strong>{(text.Length > 0 ? " " + text : "")}</p>";
        }

        /// <summary>An example from the catalog. An expression is shown echoed, so running it prints its value.</summary>
        internal static string ExampleScript(string example)
        {
            string text = example.Replace("\r\n", "\n").Trim();
            // An expression goes inside an element, where & and < have to be written the XML way.
            return text.StartsWith("<", StringComparison.Ordinal) ? text : $"<echo>{{ {text.Replace("&", "&amp;").Replace("<", "&lt;")} }}</echo>";
        }

        /// <summary>
        /// Examples that need something the docs sandbox doesn't have (a page request, a file or folder of the
        /// reader's), so they are shown but not run. A test checks that each still names a real entry.
        /// </summary>
        internal static readonly IReadOnlyDictionary<string, string> StaticExamples = new Dictionary<string, string>
        {
            ["<import>"] = "imports a script file of yours",
            ["<picker>"] = "browses the folders of your computer",
            ["@stylesheet"] = "compiles a stylesheet file of yours",
            ["<translations>"] = "reads a folder of translation files",
            ["@locale_path"] = "is for web pages",
            ["@inject"] = "takes a record from the route being answered",
            ["@read_markdown"] = "reads a Markdown file of yours",
            ["@stylesheet"] = "compiles a stylesheet file of yours",
        };

        /// <summary>What the Input box starts with for examples that ask questions.</summary>
        internal static readonly IReadOnlyDictionary<string, string> ExampleInputs = new Dictionary<string, string>
        {
            ["<input>"] = "Joan\n42\n",
            ["<menu>"] = "1\n1, 3\n",
            ["<confirm>"] = "y\n",
            ["<pause>"] = "\n",
        };

        private static string Example(string key, string example, string package)
        {
            string code = ExampleScript(example);
            // KScript.Style's command examples are stylesheet text (.ks.css), not scripts.
            bool stylesheet = package == "KScript.Style" && !example.TrimStart().StartsWith("<", StringComparison.Ordinal);
            if (stylesheet) return "<div class=\"example\"><div class=\"example-label\">Example (in a .ks.css file)</div>" + Html.Code(example.Trim(), "css") + "</div>";
            if (CanRun(package) && !code.StartsWith("<KScript.", StringComparison.Ordinal) && !StaticExamples.ContainsKey(key))
            {
                if (package != "KScript.Core" && !code.Contains("<import", StringComparison.Ordinal))
                    code = $"<import package=\"{package}\" />\n" + code;
                return "<div class=\"example\"><div class=\"example-label\">Example</div>" + Html.Try(code, input: ExampleInputs.GetValueOrDefault(key)) + "</div>";
            }
            return "<div class=\"example\"><div class=\"example-label\">Example</div>" + Html.Code(code, "xml") + "</div>";
        }
    }
}

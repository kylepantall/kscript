using System;
using System.Collections.Generic;
using System.Linq;
using KScript.Syntax.Text;

namespace KScript.Metadata
{
    /// <summary>
    /// The one rule for whether a value of one kind can go where a parameter declares a type: <c>least: { }</c> for a
    /// bool, <c>count: fn() => 1</c> for a number, <c>by: 5</c> for a function. The run (the binder, with the value it
    /// was given), <c>kscript check</c> and the editor (with the kind the value is written as) all ask here, so they
    /// agree and say the same thing.
    /// </summary>
    /// <remarks>
    /// Only the basic types are judged (text, numbers, true/false, lists, maps, functions, dates), and only kinds that
    /// never become one another: a number is fine for text (it is written as text), text that reads as a number is fine
    /// for a number, and <c>'yes'</c> is fine for a bool, as the binder converts them. Every other type (a native
    /// type, a model, a word union) has checks of its own, so it is left alone here.
    /// </remarks>
    public static class ArgumentKinds
    {
        private static readonly HashSet<string> Judged = new HashSet<string>(StringComparer.Ordinal)
        {
            KType.String, "int", "float", KType.Number, KType.Bool, KType.List, KType.Map, KType.Fn, KType.Date,
        };

        /// <summary>
        /// Why a value of <paramref name="kind"/> (a <see cref="KType"/> name) can't be passed for a parameter declared
        /// <paramref name="declared"/>, as the end of "The 'name' argument needs ...": <c>true or false, but this is a
        /// map</c>. Null when it fits, or when the type or the kind isn't one this rule judges.
        /// <paramref name="text"/> is the value when it is text the caller can see (a quoted literal at check time, any
        /// text at run time), so <c>'3'</c> fits a number and <c>'three'</c> doesn't.
        /// </summary>
        public static string Problem(string declared, string kind, string text = null)
        {
            if (string.IsNullOrWhiteSpace(declared) || kind is null or KType.Any or KType.Null) return null;
            // Text is read for what it says; without it the answer is the same every time, so a call made in a loop asks once.
            if (text != null) return Judge(declared, kind, text);
            var key = (declared, kind);
            if (Answers.TryGetValue(key, out string known)) return known;
            string answer = Judge(declared, kind, null);
            if (Answers.Count < 4096) Answers[key] = answer;
            return answer;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string), string> Answers = new();

        private static string Judge(string declared, string kind, string text)
        {
            if (ContentProblem(declared, kind) is string content) return content;
            List<string> members = TypeText.Members(TypeText.WithoutOptional(declared)).Select(TypeText.WithoutOptional).ToList();
            List<string> judged = new List<string>();
            foreach (string member in members)
            {
                string type = Normal(member);
                // A member this rule doesn't judge (a native type, a model, a type parameter, a word) might take it.
                if (type == null) return null;
                if (Fits(type, kind, text)) return null;
                judged.Add(type);
            }
            return judged.Count == 0 ? null : $"{string.Join(" or ", judged.Select(Need).Distinct())}, but {Got(kind, text)}";
        }

        /// <summary>
        /// Text that is content already (a <c>```csv</c> block, json, Markdown, a fenced file) where a parameter wants a
        /// different native type, such as a file path: <c>@read_csv($data)</c> with csv in $data. Its text would be read
        /// as a path, so it is an error rather than a file that can't be found. Null when it fits.
        /// </summary>
        private static string ContentProblem(string declared, string kind)
        {
            if (!IsContent(kind)) return null;
            List<string> members = TypeText.Members(TypeText.WithoutOptional(declared)).Select(m => TypeText.WithoutArguments(TypeText.WithoutOptional(m))?.Trim()).ToList();
            if (members.Count == 0 || members.Any(m => string.IsNullOrEmpty(m) || m == kind || NativeTypes.Get(m) == null || IsContent(m))) return null;
            return $"{string.Join(" or ", members.Select(m => NativeTypes.Get(m).WithArticle).Distinct())}, but this is {Content(kind)}";
        }

        private static string Content(string kind) => kind switch
        {
            KType.Csv => "csv text",
            "json" => "json text",
            KType.Markdown => "Markdown text",
            KType.Latex => "LaTeX source",
            _ => "fenced source",
        };

        /// <summary>Values that hold a document's text rather than name something: csv, json, Markdown, LaTeX and fenced files.</summary>
        public static bool IsContent(string kind) => kind is KType.Csv or "json" or KType.Markdown or KType.Latex or KType.FormattedFile;

        /// <summary>
        /// The whole message for an argument: <c>The 'least' argument needs true or false, but this is a map.</c>, with how
        /// to write a flag or a function when <paramref name="declared"/> is one.
        /// </summary>
        public static string Message(string parameter, string problem, string declared = null)
        {
            string type = Normal(TypeText.WithoutOptional(declared ?? string.Empty));
            if (problem.EndsWith(", but this is csv text", StringComparison.Ordinal))
                return $"The '{parameter}' argument needs {problem}, not a file. Read its cells with ->cells().";
            return $"The '{parameter}' argument needs {problem}." + type switch
            {
                KType.Bool => $" It is a flag: write {parameter} on its own for true, or not {parameter} for false.",
                KType.Fn => " Pass a function such as fn(item) => ..., or a function reference such as @handler.",
                _ => string.Empty,
            };
        }

        /// <summary>The type as this rule reads it (<c>string[]</c> and <c>list&lt;T&gt;</c> are lists), or null when it doesn't judge it.</summary>
        private static string Normal(string type)
        {
            string t = TypeText.WithoutArguments(type)?.Trim();
            if (string.IsNullOrEmpty(t)) return null;
            if (TypeText.IsList(t) || t.StartsWith("list<", StringComparison.Ordinal)) return KType.List;
            if (t.StartsWith("map<", StringComparison.Ordinal)) return KType.Map;
            if (t.StartsWith("fn(", StringComparison.Ordinal)) return KType.Fn;
            return Judged.Contains(t) ? t : null;
        }

        private static bool Fits(string type, string kind, string text) => type switch
        {
            // Anything but a list, a map or a function is written as text.
            KType.String => kind is not (KType.List or KType.Map or KType.Fn),
            "int" or "float" or KType.Number => kind == KType.Number || (kind == KType.String && (text == null || NumberText.IsNumber(text.Trim()))),
            KType.Bool => kind == KType.Bool || (kind == KType.String && (text == null || FlagText.Read(text) != null)),
            KType.List => kind == KType.List,
            KType.Map => kind == KType.Map,
            KType.Fn => kind == KType.Fn,
            KType.Date => kind is KType.Date or KType.String,
            _ => true,
        } || !IsBasic(kind);

        /// <summary>A value of a type this rule doesn't know (a file, a record of a model) is left to the type's own checks.</summary>
        private static bool IsBasic(string kind) =>
            kind is KType.String or KType.Number or KType.Bool or KType.List or KType.Map or KType.Fn or KType.Date;

        private static string Need(string type) => type switch
        {
            KType.String => "text",
            "int" or "float" or KType.Number => "a number",
            KType.Bool => "true or false",
            KType.List => "a list",
            KType.Map => "a map",
            KType.Fn => "a function",
            KType.Date => "a date",
            _ => type,
        };

        private static string Got(string kind, string text) => kind switch
        {
            KType.String when text != null => $"'{(text.Length > 40 ? text.Substring(0, 40) + "…" : text)}' is text",
            KType.String => "this is text",
            KType.Number => "this is a number",
            KType.Bool => "this is true or false",
            KType.List => "this is a list",
            KType.Map => "this is a map",
            KType.Fn => "this is a function",
            KType.Date => "this is a date",
            _ => $"this is {kind}",
        };
    }
}

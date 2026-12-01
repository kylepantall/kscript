using System.Collections.Generic;
using System.Linq;
using KScript.Metadata;
using KScript.Syntax.Markup;

namespace KScript.Language.Features
{
    /// <summary>
    /// The one rule for what Enter writes for an argument in a .kscript file, worked out from what the argument takes,
    /// so the caret lands where the value goes and the value is already in its cleanest form:
    /// <list type="bullet">
    /// <item>a list (columns, names, fields) is <c>[$1]</c>, or a choice of its words in brackets;</item>
    /// <item>one of a fixed set of words is a choice of those words, written bare (<c>type: string</c>);</item>
    /// <item>a true/false option is its bare name (<c>unique</c>), since naming a flag turns it on;</item>
    /// <item>statements are <c>{ $1 }</c>, a path is <c>/$1</c>, a function is <c>@$1</c>;</item>
    /// <item>text is <c>'$1'</c>: single quotes, as nothing is filled in yet;</item>
    /// <item>a name or a value (a variable, an expression, a duration) is written bare: <c>$1</c>.</item>
    /// </list>
    /// </summary>
    internal static class ArgumentSnippets
    {
        /// <summary><c>name: value</c> with the value's placeholder numbered <paramref name="tab"/>, or the bare name for a flag.</summary>
        internal static string Argument(AttributeInfo a, int tab, bool named = true)
        {
            if (a.Kind == AttributeKind.Bool)
            {
                return a.Name;
            }
            return (named ? a.Name + ": " : string.Empty) + Value(a, tab);
        }

        /// <summary>The value's placeholder alone.</summary>
        internal static string Value(AttributeInfo a, int tab)
        {
            string at = "$" + tab;
            if (a.Kind == AttributeKind.Statements)
            {
                return "{ " + at + " }";
            }
            if (a.ListWords is { Count: > 0 } listWords)
            {
                return "[" + Choice(listWords, tab) + "]";
            }
            if (CodeArguments.IsList(a.Kind, a))
            {
                return "[" + at + "]";
            }
            if (a.Kind == AttributeKind.Enum && a.Options.Count > 0)
            {
                return Choice(a.Options, tab);
            }
            if (a.Kind == AttributeKind.FunctionReference)
            {
                return "@" + at;
            }
            if (a.Type == "slash_path")
            {
                return "/" + at;
            }
            if (CodeArguments.IsText(a.Kind) && !a.IsName)
            {
                return "'" + at + "'";
            }
            return at;
        }

        /// <summary>True when the editor should list values straight after the snippet goes in: names it can suggest.</summary>
        internal static bool SuggestsValues(AttributeInfo a) =>
            a.Kind != AttributeKind.Bool && a.ListWords == null && a.Kind != AttributeKind.Enum
            && (a.IsNameList || a.Type != null && a.Type != "slash_path" && a.Type != "duration");

        /// <summary><c>${1|a,b,c|}</c>: VS Code offers the words to pick from.</summary>
        private static string Choice(IEnumerable<string> words, int tab) =>
            "${" + tab + "|" + string.Join(",", words.Select(Escape)) + "|}";

        private static string Escape(string word) => word.Replace("\\", "\\\\").Replace("|", "\\|").Replace(",", "\\,").Replace("$", "\\$").Replace("}", "\\}");
    }
}

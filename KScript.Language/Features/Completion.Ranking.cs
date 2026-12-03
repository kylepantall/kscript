namespace KScript.Language.Features
{
    public sealed partial class LanguageService
    {
        /// <summary>The types most fields, parameters and casts use: first in any list of types.</summary>
        private static readonly string[] CommonTypes = { "string", "int", "number", "bool", "date", "email" };

        /// <summary>The errors code most often catches or expects: after the project's own, before the rest.</summary>
        private static readonly string[] CommonErrors = { "Validation", "NotFound", "ModelNotFound", "FileNotFound", "Http", "Authorization", "Type", "Argument", "Timeout" };

        /// <summary>The control-flow elements a body most often starts: after the project's components, before the rest.</summary>
        private static readonly string[] CommonElements = { "if", "for", "let", "set", "echo", "log", "else", "fn", "return", "call" };

        /// <summary>The query methods a model is most often called with: first after <c>Post-&gt;</c>.</summary>
        private static readonly string[] CommonQueryMethods = { "where", "find", "create", "all", "order_by", "first", "paginate", "count", "update", "delete" };

        /// <summary>The expect() matchers most tests use.</summary>
        private static readonly string[] CommonMatchers = { "equals", "type", "throws", "has", "count", "contains", "matches", "not_equals" };

        /// <summary>The folders that hold the scripts an import names, first in a path list.</summary>
        private static readonly string[] ScriptFolders = { "types/", "models/", "lib/", "errors/", "events/", "jobs/" };

        private static int Common(List<CompletionItem> items, string[] names) => items.Count(i => names.Contains(i.Label.TrimEnd(':'), StringComparer.Ordinal));

        /// <summary>
        /// Puts the likely choices first in the long alphabetical lists: a list of types starts string, int, number,
        /// bool, date, email, then the types this file has, then the project's others (which add an import); a list of errors starts with the project's, then the common
        /// ones; a list of elements starts with the project's components, then if, for, let and the like; a model's query
        /// methods start where, find, create; expect()'s matchers start equals, type, throws; an import's folders start
        /// types/, models/, lib/. Any other list keeps its order.
        /// </summary>
        internal static List<CompletionItem> Ranked(List<CompletionItem> items)
        {
            if (items.Count < 8) return items;
            Func<CompletionItem, int> tier = null;
            if (items.Count(i => CommonTypes.Contains(i.Label, StringComparer.Ordinal) && i.Kind == CompletionKind.Value) >= 4
                && items.Count(i => i.Kind == CompletionKind.Value) * 2 > items.Count)
            {
                tier = i => Array.IndexOf(CommonTypes, i.Label) is int at and >= 0 ? at
                    : i.Label.Length > 0 && char.IsUpper(i.Label[0]) && i.Kind == CompletionKind.Value ? (i.AdditionalEdits is { Count: > 0 } ? 11 : 10) : 20;
            }
            else if (items.Count(i => i.Detail?.StartsWith("built-in error", StringComparison.Ordinal) == true) * 2 > items.Count)
            {
                tier = i => i.Detail?.StartsWith("built-in error", StringComparison.Ordinal) != true ? 0
                    : Array.IndexOf(CommonErrors, i.Label) is int at and >= 0 ? 1 + at : 20;
            }
            else if (items.Count(i => i.Kind == CompletionKind.Element) * 2 > items.Count && items.Any(i => i.Kind == CompletionKind.Element && CommonElements.Contains(i.Label, StringComparer.Ordinal)))
            {
                tier = i => i.Kind != CompletionKind.Element ? 30
                    : i.Detail?.Contains("component", StringComparison.OrdinalIgnoreCase) == true ? 0
                    : Array.IndexOf(CommonElements, i.Label) is int at and >= 0 ? 1 + at : 20;
            }
            else if (items.Count(i => i.Kind == CompletionKind.Method) * 2 > items.Count && items.Any(i => i.Label == "where") && Common(items, CommonQueryMethods) >= 3)
            {
                tier = i => Array.IndexOf(CommonQueryMethods, i.Label) is int at and >= 0 ? at : 50;
            }
            else if (items.Any(i => i.Label.TrimEnd(':') == "equals") && items.Any(i => i.Label.TrimEnd(':') == "throws") && Common(items, CommonMatchers) >= 4)
            {
                tier = i => Array.IndexOf(CommonMatchers, i.Label.TrimEnd(':')) is int at and >= 0 ? at : 50;
            }
            else if (items.Count(i => i.Kind is CompletionKind.Folder or CompletionKind.File) * 2 > items.Count && Common(items, ScriptFolders) >= 2)
            {
                tier = i => Array.IndexOf(ScriptFolders, i.Label) is int at and >= 0 ? at : 50;
            }
            if (tier == null) return items;
            List<CompletionItem> ordered = items.Select((item, index) => (item, index))
                .OrderBy(x => x.item.SortText ?? x.item.Label, StringComparer.Ordinal).Select((x, rank) => (x.item, rank))
                .OrderBy(x => tier(x.item)).ThenBy(x => x.rank).Select(x => x.item).ToList();
            return ordered.Select((i, n) => Resorted(i, n.ToString("D4", System.Globalization.CultureInfo.InvariantCulture))).ToList();
        }

        private static CompletionItem Resorted(CompletionItem i, string sort) => new CompletionItem
        {
            Label = i.Label, Kind = i.Kind, Detail = i.Detail, Documentation = i.Documentation, IsSnippet = i.IsSnippet,
            InsertText = i.InsertText, ReplaceSpan = i.ReplaceSpan, SortText = sort, FilterText = i.FilterText,
            Deprecated = i.Deprecated, SuggestAgain = i.SuggestAgain, ShowsSignature = i.ShowsSignature, AdditionalEdits = i.AdditionalEdits,
        };
    }
}

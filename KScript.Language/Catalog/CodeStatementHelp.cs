using KScript.Metadata;

namespace KScript.Language.Catalog;

/// <summary>Code syntax for statements whose XML representation has a different argument layout.</summary>
public static class CodeStatementHelp
{
    public static bool OptionsFollowName(string name) => name is "type" or "model" or "error" or "job";

    public static IEnumerable<AttributeInfo> Options(ElementInfo element)
    {
        if (OptionsFollowName(element.Name))
            return element.Attributes.Where(attribute => attribute.Name is not ("name" or "with" or "extends" or "fields"));
        return For(element.Name) == null ? element.Attributes : Enumerable.Empty<AttributeInfo>();
    }

    /// <summary>How a statement is written in a .kscript file: the Lexicon's help, or how to write an element that has no statement of its own.</summary>
    public static string For(string name) => KScript.Syntax.Grammar.Lexicon.Statement(name)?.Help ?? name switch
    {
        "case" or "when" or "default" => "Use a match arm such as `0 => 'zero'`, or `_ => 'other'` for the fallback.",
        "let" or "set" or "do" => "Write an assignment like `$total = 10` or a standalone call such as `@save($total)`.",
        "field" => "Write a field inside the type or model body, such as `name: string` or `due?: date`.",
        _ => null,
    };
}

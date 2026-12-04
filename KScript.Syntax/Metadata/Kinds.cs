using System;
using System.Collections.Generic;
using System.Linq;

namespace KScript.Metadata
{
    // The vocabulary that describes elements and commands. Packages (KScript.Core, KScript.Terminal...) describe
    // what they provide with these, and the language server reads the same descriptions, so the runtime and the
    // editor can't disagree.

    /// <summary>How an attribute's (or argument's) value is read.</summary>
    public enum AttributeKind
    {
        /// <summary>One expression: <c>test="$n lt 3"</c>.</summary>
        Expression,

        /// <summary>A comma separated list of expressions: <c>is="2, 3"</c>.</summary>
        ExpressionList,

        /// <summary>Text with <c>{ }</c> interpolation: <c>href="/people/{$p.id}"</c>.</summary>
        Template,

        /// <summary>A variable name that the element declares: <c>name="count"</c>.</summary>
        DeclareVariable,

        /// <summary>One or more variable names the element declares, comma separated: <c>each="key, value"</c>.</summary>
        DeclareVariables,

        /// <summary>A variable that must already exist: <c>&lt;set name="count"&gt;</c>.</summary>
        VariableReference,

        /// <summary>Function parameters: <c>params="who, greeting = 'Hello'"</c>.</summary>
        Parameters,

        /// <summary>The name of a function the element declares.</summary>
        DeclareFunction,

        /// <summary>The name of a <c>&lt;fn&gt;</c> function.</summary>
        FunctionReference,

        /// <summary>A comma separated list of function names.</summary>
        FunctionReferences,

        /// <summary>A file path relative to the document.</summary>
        Path,

        /// <summary>A CSS selector.</summary>
        Selector,

        /// <summary>One of a fixed set of words (see the attribute's options).</summary>
        Enum,

        /// <summary>true/false (yes/no is still read in XML attributes).</summary>
        Bool,

        /// <summary>Plain text.</summary>
        Text,

        /// <summary>Statements run when something happens, such as a click: <c>on_click="$count += 1"</c>. <c>$event</c> describes it.</summary>
        Statements,

        /// <summary>A type: a built-in (see the attribute's options), an &lt;enum&gt; or a &lt;type&gt;, with <c>[]</c> for a list and <c>?</c> to allow null.</summary>
        TypeName,

        /// <summary>Types, comma separated or in brackets: <c>with="User, Auditable"</c>.</summary>
        TypeNames,

        /// <summary>The fields of a &lt;type&gt; on one line: <c>login: string, id?: int, tags: string[] = []</c>.</summary>
        Fields,

        /// <summary>An error type: a built-in such as Validation or one an &lt;error&gt; declares. Some attributes take a list: <c>[IO, Network]</c>.</summary>
        ErrorType,
    }

    /// <summary>Which parts of an element's text are used as written rather than interpolated.</summary>
    public enum TextLiterals
    {
        /// <summary>All of it is a template: <c>{ }</c> and <c>$name</c> insert values.</summary>
        None,

        /// <summary>A template, except LaTeX maths between <c>\(</c> and <c>\)</c> or <c>\[</c> and <c>\]</c>, whose braces are kept.</summary>
        Maths,

        /// <summary>None of it: the text is used exactly as written (LaTeX maths, source code).</summary>
        All,
    }

    /// <summary>What an element's content holds.</summary>
    public enum ContentKind
    {
        /// <summary>Nothing: the element is normally self-closing.</summary>
        Empty,

        /// <summary>KScript elements to run.</summary>
        Statements,

        /// <summary>Text with <c>{ }</c> and bare <c>$name</c> references.</summary>
        Template,

        /// <summary>A single expression.</summary>
        Expression,

        /// <summary>Assignment statements separated by <c>;</c>.</summary>
        AssignmentStatements,

        /// <summary>HTML to output, with KScript elements and <c>{ }</c> inside.</summary>
        Markup,
    }

    /// <summary>
    /// The rules every element's content follows, worded once so the editor, <c>kscript check</c> and the runtime
    /// report them the same way.
    /// </summary>
    public static class ContentRules
    {
        /// <summary>
        /// An element whose content is <see cref="ContentKind.Empty"/> was given some: text, elements or, in a .kscript
        /// file, a <c>{ }</c> body. It is an error, never a warning: the content would otherwise be silently dropped.
        /// </summary>
        public static KScript.Syntax.Wording NoContent(string name) => new KScript.Syntax.Wording(
            $"<{name}> doesn't take any content; write it as <{name} ... />.",
            $"{name} doesn't take a body; remove the {{ }} after it.");

        /// <summary>A statement written outside the statements it belongs in: <c>return</c> outside a <c>fn</c>, <c>case</c> outside a <c>match</c>.</summary>
        public static KScript.Syntax.Wording MustBeInside(string name, IReadOnlyList<string> parents) => new KScript.Syntax.Wording(
            $"<{name}> must be inside {Or(parents.Select(p => "<" + p + ">").ToList())}.",
            $"'{name}' only works inside {Or(parents)}.");

        /// <summary><c>break</c> or <c>continue</c> with no loop around it (a loop's body ends at the function it is in).</summary>
        public static KScript.Syntax.Wording OutsideLoop(string word) => new KScript.Syntax.Wording(
            $"<{word}/> must be inside a loop (<for> or <while>).",
            $"'{word}' only works inside a loop (for or while).");

        private static string Or(IReadOnlyList<string> words) =>
            words.Count <= 1 ? string.Concat(words) : string.Join(", ", words.Take(words.Count - 1)) + " or " + words[words.Count - 1];

        /// <summary>
        /// Where a body that shouldn't be there starts: in a .kscript file its <c>{</c> (<c>break {</c>, <c>DropTable(...) {</c>),
        /// which the checker and the run both point at. Null when the body isn't braced, as in XML.
        /// </summary>
        public static int? OpeningBrace(string text, KScript.Syntax.Markup.MarkupElement e)
        {
            int at = e.ContentSpan.Start;
            if (text == null || at <= 0 || at > text.Length) return null;
            if (at < text.Length && text[at] == '{') return at;
            return text[at - 1] == '{' ? at - 1 : null;
        }

        /// <summary>True if <paramref name="child"/> is one of the steps of <paramref name="parent"/>: it names it in MustBeInside.</summary>
        public static bool IsStepOf(ElementInfo child, ElementInfo parent) =>
            child?.MustBeInside != null && parent != null
            && child.MustBeInside.Contains(ElementInfo.BareName(parent.Name), StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// <paramref name="parent"/>'s element when it holds only its steps (<see cref="ElementInfo.StepsOnly"/>), so
        /// that rule applies to what is written directly inside it; null when anything may go there.
        /// <paramref name="lookup"/> finds an element by its bare name. The runtime, the analyzer and completion all
        /// ask this, then <see cref="Fits"/>.
        /// </summary>
        public static ElementInfo StepsHolder(KScript.Syntax.Markup.MarkupElement parent, Func<string, ElementInfo> lookup) =>
            parent != null && lookup(ElementInfo.BareName(parent.Name)) is { StepsOnly: true } holder ? holder : null;

        /// <summary>
        /// True if <paramref name="child"/> may go directly inside an element whose <see cref="StepsHolder"/> is
        /// <paramref name="holder"/>: anything may when there is none, otherwise only one of its steps. A null child is
        /// code that isn't an element of the catalog.
        /// </summary>
        public static bool Fits(ElementInfo holder, ElementInfo child) => holder == null || IsStepOf(child, holder);

        /// <summary>The steps that may go directly inside <paramref name="parent"/>, in the order they were registered.</summary>
        public static List<string> StepsOf(ElementInfo parent, IEnumerable<ElementInfo> all) =>
            all.Where(e => IsStepOf(e, parent)).Select(e => e.Name).Distinct(StringComparer.Ordinal).ToList();

        /// <summary>Something that isn't one of its steps was written directly inside a <see cref="ElementInfo.StepsOnly"/> element.</summary>
        public static KScript.Syntax.Wording OnlySteps(ElementInfo parent, IEnumerable<ElementInfo> all)
        {
            List<string> steps = StepsOf(parent, all);
            string run = parent.CodeStep;
            return new KScript.Syntax.Wording(
                $"<{parent.Name}> holds only its steps: {string.Join(", ", steps.Select(s => "<" + s + ">"))}."
                    + (run != null ? $" Put other code in a <{run}> step." : string.Empty),
                $"{parent.Name} holds only its steps: {string.Join(", ", steps)}."
                    + (run != null ? $" Put other code in a {run} {{ }} step." : string.Empty));
        }
    }

    /// <summary>Where an element can be used.</summary>
    [Flags]
    public enum ElementContext
    {
        Script = 1,
        Page = 2,
        Everywhere = Script | Page,
    }
}

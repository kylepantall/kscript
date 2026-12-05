using System.Globalization;
using System.Text.RegularExpressions;

using KScript.Syntax;
using KScript.Syntax.Markup;

namespace KScript.Runtime
{
    /// <summary>
    /// One <c>validate</c> rule: an expression that must be true, and what to say when it isn't. In a refinement
    /// type the value is <c>$value</c>; in a struct, each field is its own variable.
    /// </summary>
    public sealed class Validator
    {
        internal Validator(DecodedText test, string message)
        {
            Test = test;
            Message = message;
        }

        internal DecodedText Test { get; }

        public string Message { get; }

        public string Source => Test.Value.Trim();

        /// <summary>The problem to report: the message, or the rule itself.</summary>
        internal string Failure => Message ?? $"doesn't pass the rule {Source}";
    }

    /// <summary>
    /// The rules of a refinement type, a field, or a type given arguments where it is used (<c>uuid(v: 4)</c>):
    /// <c>min</c>, <c>max</c>, <c>pattern</c>, <c>one_of</c> and <c>not</c>, options of the base type (such as a
    /// uuid's <c>v</c>), and <c>validate</c> and <c>normalize</c>. All but the last two are plain values.
    /// </summary>
    public sealed class TypeRules
    {
        /// <summary>The rules every type can have, as attributes of &lt;type&gt; and &lt;field&gt; and as type arguments.</summary>
        public static IReadOnlyList<string> Attributes => KScript.Syntax.Grammar.Lexicon.TypeRuleAttributes;

        /// <summary>
        /// Rules that ask the database (KScript.Data): <c>unique: Post.slug</c> (no record has the value yet) and
        /// <c>exists: User.id</c> (a record has it). They are type arguments of a field, such as
        /// <c>slug: string(unique: Post.slug)</c>, so a request type answers a duplicate with 422 naming the field.
        /// </summary>
        public static readonly string[] DatabaseRules = { "unique", "exists" };

        /// <summary>
        /// Checks a database rule: given the rule, its target (<c>Post.slug</c>) and the value, the problem or null.
        /// KScript.Data sets it; without it, a database rule is an error that says to import KScript.Data.
        /// </summary>
        public static Func<Interpreter, Scope, Module, string, string, object, string> DatabaseCheck { get; set; }

        /// <summary>The plain rules and options by name: numbers, text, bools and lists.</summary>
        internal Dictionary<string, object> Options { get; } = new Dictionary<string, object>(StringComparer.Ordinal);

        internal DecodedText Normalize { get; set; }

        /// <summary>
        /// <c>value: .group(1)->to_int()</c>: what a value of the type reads as wherever it is used, worked out from the
        /// checked value once every rule has passed. Null when the value reads as itself.
        /// </summary>
        internal DecodedText Computed { get; set; }
        internal List<Validator> Validators { get; } = new List<Validator>();

        internal RegexValue Pattern { get; private set; }

        internal string MinText => Text("min");
        internal string MaxText => Text("max");
        internal string PatternText => Options.TryGetValue("pattern", out object p) && p is RegexValue r ? r.Text : Text("pattern");
        internal List<object> OneOf => Options.TryGetValue("one_of", out object v) ? v as List<object> : null;
        internal List<object> Not => Options.TryGetValue("not", out object v) ? v as List<object> : null;

        private string Text(string key) => Options.TryGetValue(key, out object v) && v != null ? Values.ToStr(v).Trim() : null;

        public bool IsEmpty => Options.Count == 0 && Normalize == null && Computed == null && Validators.Count == 0;

        /// <summary>
        /// Rules from plain values: type arguments (<c>uuid(v: 4)</c>) or a type's defaults in kscript.json. Returns
        /// null with <paramref name="error"/> when one isn't valid.
        /// </summary>
        public static TypeRules FromOptions(IEnumerable<KeyValuePair<string, object>> options, out string error)
        {
            var rules = new TypeRules();
            foreach (KeyValuePair<string, object> kv in options)
            {
                object value = kv.Value;
                // one_of: 'a, b' is the same as one_of: ['a', 'b'].
                if (kv.Key is "one_of" or "not" or "domains" && value is string list)
                    value = list.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0).Select(p => (object)p).ToList();
                rules.Options[kv.Key] = value;
            }
            error = rules.Compile();
            return error == null ? rules : null;
        }

        /// <summary>Reads the rule attributes of a &lt;type&gt; or &lt;field&gt;.</summary>
        internal static TypeRules Read(MarkupElement e, ElementRun run)
        {
            var options = new List<KeyValuePair<string, object>>();
            foreach (string name in Attributes)
            {
                MarkupAttribute attr = e.GetAttribute(name);
                if (attr?.Value == null) continue;
                object value = attr.ValueText;
                if (name is "one_of" or "not")
                {
                    value = PlainItems(attr.ValueText) ?? throw run.Error(ListProblem(name, attr.ValueText), name, ErrorTypes.Syntax);
                }
                options.Add(new KeyValuePair<string, object>(name, value));
            }
            return FromOptions(options, out string error) ?? throw run.Error(error, "pattern", ErrorTypes.Syntax);
        }

        private string Compile()
        {
            if (PatternText == null) return null;
            // A regex value or literal (/^[a-z]+$/i) keeps its flags; plain text is the pattern itself.
            if (Options["pattern"] is RegexValue value)
            {
                Pattern = value;
                return null;
            }
            if (!RegexValue.TryParse(PatternText, out RegexValue parsed, out string reason)) return $"pattern {PatternText} isn't a regular expression: {reason}.";
            Pattern = parsed;
            return null;
        }

        /// <summary>These rules on top of <paramref name="defaults"/>: a rule given here replaces the default one.</summary>
        internal TypeRules Over(TypeRules defaults)
        {
            if (defaults == null) return this;
            var merged = new TypeRules { Normalize = Normalize ?? defaults.Normalize, Computed = Computed ?? defaults.Computed };
            foreach (KeyValuePair<string, object> kv in defaults.Options) merged.Options[kv.Key] = kv.Value;
            foreach (KeyValuePair<string, object> kv in Options) merged.Options[kv.Key] = kv.Value;
            merged.Validators.AddRange(defaults.Validators);
            merged.Validators.AddRange(Validators);
            merged.Compile();
            return merged;
        }

        /// <summary>A <c>&lt;validate test message&gt;</c>, <c>&lt;normalize value&gt;</c> or <c>&lt;value value&gt;</c> inside a type.</summary>
        internal bool TryAddChild(MarkupElement e, ElementRun run, bool allowNormalize)
        {
            switch (e.Name)
            {
                case "validate":
                    DecodedText test = e.GetAttribute("test")?.Value ?? throw run.Error($"<validate> needs a test: test=\"$value > 0\".", null, ErrorTypes.Syntax);
                    Validators.Add(new Validator(test, e.GetAttributeValue("message")));
                    return true;
                case "normalize":
                    if (!allowNormalize) throw run.Error($"<normalize> only goes in a type made with with=\"...\" from one other type, such as <type name=\"Slug\" with=\"string\">.", null, ErrorTypes.Syntax);
                    if (Normalize != null) throw run.Error($"A type can only have one <normalize>.", null, ErrorTypes.Syntax);
                    Normalize = e.GetAttribute("value")?.Value ?? throw run.Error($"<normalize> needs a value: value=\"$value->lower()\".", null, ErrorTypes.Syntax);
                    CheckCallback(Normalize, run, CodeArguments.NormalizerArity);
                    return true;
                case "value":
                    // Reported at the rule line itself, as the editor reports it.
                    if (!allowNormalize) throw Interpreter.Located(new KScriptException(KScript.Metadata.ComputedValues.OnlyOnRefinement, ErrorTypes.Syntax), run.Module, e.Span.Start);
                    if (Computed != null) throw Interpreter.Located(new KScriptException(KScript.Metadata.ComputedValues.OnlyOne, ErrorTypes.Syntax), run.Module, e.Span.Start);
                    Computed = e.GetAttribute("value")?.Value ?? throw Interpreter.Located(new KScriptException(KScript.Metadata.ComputedValues.NeedsResult, ErrorTypes.Syntax), run.Module, e.Span.Start);
                    CheckCallback(Computed, run, KScript.Metadata.ComputedValues.Arity);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>A <c>fn(x) => ...</c> given to normalize: or value: takes the one value it is given.</summary>
        private static void CheckCallback(DecodedText rule, ElementRun run, string arity)
        {
            if (run.Interpreter.GetParse(run.Module, rule, Interpreter.ParseMode.Expression).Root is LambdaNode lambda
                && lambda.DotName == null && lambda.Parameters.Count != 1)
                throw Interpreter.Located(new KScriptException(arity, ErrorTypes.Syntax), run.Module, rule.ToSource(lambda.Span.Start));
        }

        /// <summary>
        /// The problems with <paramref name="value"/> (already converted to the base type). <paramref name="convert"/>
        /// converts the items of one_of and not to the base type, so they compare the same way. <paramref name="self"/> is
        /// the value as its refinement type, so a validate rule can call the type's methods and <c>.group(1)</c>.
        /// </summary>
        internal IEnumerable<string> Check(Interpreter interpreter, object value, Scope closure, Module module, Func<object, object> convert, object self = null)
        {
            // validate and the database rules can rely on the plain rules: [/0]'s divisor is only read once the
            // pattern has matched, so a value that fails the pattern gets that one problem rather than a rule's error.
            bool plainProblems = false;
            foreach (string problem in CheckPlain(value, convert, interpreter))
            {
                plainProblems = true;
                yield return problem;
            }
            if (plainProblems) yield break;
            foreach (string rule in DatabaseRules)
            {
                if (!Options.TryGetValue(rule, out object target) || target == null || value == null) continue;
                if (DatabaseCheck == null) throw new KScriptException($"{rule}: asks the database, which needs import KScript.Data.", ErrorTypes.Import);
                if (DatabaseCheck(interpreter, closure, module, rule, Values.ToStr(target), value) is string problem) yield return problem;
            }
            foreach (Validator v in Validators)
            {
                Scope s = closure.Child();
                s.Declare("value", value);
                if (self != null) s.Declare("this", self);
                if (!Values.Truthy(interpreter.EvaluateText(v.Test, s, module))) yield return v.Failure;
            }
        }

        /// <summary>Every rule but validate: these need no interpreter, so the editor checks literals with them too.</summary>
        public IEnumerable<string> CheckPlain(object value, Func<object, object> convert) => CheckPlain(value, convert, null);

        /// <summary>Checks the remaining static rules after an editor has tested one_of and not as sets.</summary>
        internal bool AcceptsKnownChoice(object value) => !CheckPlain(value, null, null, checkMembership: false).Any();

        private IEnumerable<string> CheckPlain(object value, Func<object, object> convert, Interpreter interpreter, bool checkMembership = true)
        {
            if (MinText != null && Below(value, MinText, out string minMessage)) yield return minMessage;
            if (MaxText != null && Above(value, MaxText, out string maxMessage)) yield return maxMessage;
            if (Pattern != null)
            {
                bool matches;
                try
                {
                    matches = interpreter != null && value is string text
                        ? interpreter.MatchesRefinement(Pattern, text)
                        : Pattern.Regex.IsMatch(TextOf(value));
                }
                catch (RegexMatchTimeoutException)
                {
                    matches = false;
                }
                if (!matches) yield return $"must match {PatternText}";
            }
            if (checkMembership && OneOf is List<object> oneOf)
            {
                List<object> items = oneOf.Select(convert).ToList();
                if (!items.Any(o => Values.StrictEquals(o, value))) yield return $"must be one of {string.Join(", ", items.Select(o => o == null ? "null" : Values.ToStr(o)))}";
            }
            if (checkMembership && Not is List<object> reserved && reserved.Select(convert).Any(o => Values.StrictEquals(o, value))) yield return $"is reserved ('{Values.ToStr(value)}')";
            foreach (string problem in OptionProblems(value)) yield return problem;
        }

        /// <summary>The options of semantic types: a uuid's version, an email's domains, a password's strength rules.</summary>
        private IEnumerable<string> OptionProblems(object value)
        {
            switch (value)
            {
                case UuidValue uuid when Text("v") is string v && v != "any" && v != uuid.Version.ToString(CultureInfo.InvariantCulture):
                    yield return $"must be a version {v} UUID, but it is version {uuid.Version}";
                    break;
                case EmailAddress email when Options.TryGetValue("domains", out object d) && d is List<object> domains:
                {
                    List<string> allowed = domains.Select(x => Values.ToStr(x).Trim().TrimStart('@').ToLowerInvariant()).ToList();
                    if (!allowed.Any(a => email.Domain == a || email.Domain.EndsWith("." + a, StringComparison.Ordinal)))
                        yield return $"must be at {(allowed.Count == 1 ? allowed[0] : "one of " + string.Join(", ", allowed))}";
                    break;
                }
                case NativeText native:
                    foreach (string problem in SemanticTypes.OptionProblems(native.TypeName, native, Options)) yield return problem;
                    break;
                case PasswordValue password:
                    foreach (string problem in password.RuleProblems(0, null, Flag("upper"), Flag("lower"), Flag("digit"), Flag("symbol"),
                        Flag("common"), null, Options.TryGetValue("score", out object score) ? Values.ToInt(score, "score") : 0))
                    {
                        yield return problem;
                    }
                    break;
            }
        }

        private bool Flag(string key) => Options.TryGetValue(key, out object v) && Values.Truthy(v);

        /// <summary>
        /// The items of one_of or not when they are written as literals: <c>a, b</c>, or a list such as
        /// <c>['a', 'b']</c> or <c>[@admin, @root]</c> (bare handles). Null when they need working out.
        /// </summary>
        internal static List<object> PlainItems(string text)
        {
            string raw = (text ?? string.Empty).Trim();
            if (!raw.StartsWith('[')) return raw.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0).Select(p => (object)p).ToList();
            ParseResult parsed = ExpressionParser.ParseExpression(raw);
            return parsed.Success ? PlainValue(parsed.Root) as List<object> : null;
        }

        /// <summary>A literal as a value: numbers, text, bools, lists of them, bare words, and bare <c>@name</c> (as the text '@name').</summary>
        internal static object PlainValue(ExprNode node)
        {
            switch (node)
            {
                case LiteralNode l:
                    return l.Kind switch
                    {
                        LiteralKind.Number => double.Parse(l.Value, CultureInfo.InvariantCulture),
                        LiteralKind.Bool => l.Value == "true",
                        LiteralKind.Null => null,
                        LiteralKind.Regex => RegexValue.TryParse(l.Value, out RegexValue regex, out _) ? regex : Unplain.Value,
                        _ => l.Value,
                    };
                case CommandCallNode { ArgumentList: null } r:
                    return "@" + r.Name;
                case IdentifierNode word:
                    // A bare word is its text, as for an enum: one_of: [small, large], algorithm: bcrypt.
                    return word.Name;
                case MemberNode { DottedName: string dotted }:
                    // A model's field, as unique: and exists: name one: Post.slug.
                    return dotted;
                case UnaryNode { Operator: "-", Operand: LiteralNode { Kind: LiteralKind.Number } n }:
                    return -double.Parse(n.Value, CultureInfo.InvariantCulture);
                case ListNode list:
                {
                    var items = new List<object>();
                    foreach (ExprNode item in list.Items)
                    {
                        object v = PlainValue(item);
                        if (v is Unplain) return Unplain.Value;
                        items.Add(v);
                    }
                    return items;
                }
                default:
                    return Unplain.Value;
            }
        }

        /// <summary>Marks a value that isn't plain.</summary>
        internal sealed class Unplain
        {
            public static readonly Unplain Value = new Unplain();
        }

        /// <summary>The text pattern matches: a handle with its @, a password's own text.</summary>
        internal static string TextOf(object value) => value switch
        {
            PasswordValue p => p.Secret,
            ISemanticText t => t.Text,
            _ => Values.ToStr(value),
        };

        /// <summary>What min and max measure: numbers by value, text by length (a handle without its @), lists and maps by count.</summary>
        private static double? Size(object value, out string unit)
        {
            unit = "character";
            switch (value)
            {
                case double d: unit = null; return d;
                case List<object> list: unit = "item"; return list.Count;
                case Dictionary<string, object> map: unit = "key"; return map.Count;
                case HandleName h: return h.Name.Length;
                case PasswordValue p: return p.Secret.Length;
                case ISemanticText t: return t.Text.Length;
                case string s: return s.Length;
                default: return null;
            }
        }

        private static bool Below(object value, string limit, out string message) => OutOfRange(value, limit, true, out message);

        private static bool Above(object value, string limit, out string message) => OutOfRange(value, limit, false, out message);

        private static bool OutOfRange(object value, string limit, bool isMin, out string message)
        {
            message = null;
            if (value is DateTime date)
            {
                if (!Dates.TryRead(limit, out DateTime bound)) return false;
                message = $"must be on or {(isMin ? "after" : "before")} {limit}";
                return isMin ? date < bound : date > bound;
            }
            if (Size(value, out string unit) is not double size || !double.TryParse(limit, NumberStyles.Float, CultureInfo.InvariantCulture, out double n)) return false;
            string least = isMin ? "at least" : "at most";
            message = unit == null ? $"must be {least} {limit}" : unit == "character" ? $"must be {least} {limit} character{(n == 1 ? string.Empty : "s")}" : $"must have {least} {limit} {unit}{(n == 1 ? string.Empty : "s")}";
            return isMin ? size < n : size > n;
        }

        /// <summary>
        /// Why these rules don't suit a type whose built-in root is <paramref name="root"/> (a min that isn't a
        /// number, an option the type doesn't have), or null. <paramref name="owner"/> names the type in the message.
        /// </summary>
        public string ProblemFor(string root, string owner) => Problems(root, owner).Select(p => p.Message).FirstOrDefault();

        /// <summary>
        /// Every reason these rules don't suit a type whose built-in root is <paramref name="root"/>, each with the rule
        /// it is about, so the editor can mark that rule. The runtime stops at the first; the editor shows them all.
        /// </summary>
        public IEnumerable<RuleProblem> Problems(string root, string owner)
        {
            bool numeric = root is "int" or "float" or "number";
            IReadOnlyList<string> options = SemanticTypes.OptionsOf(root);
            foreach (string key in Options.Keys)
            {
                if (!Attributes.Contains(key) && !DatabaseRules.Contains(key) && !options.Contains(key))
                    yield return new RuleProblem(key, $"{owner} has no rule or option '{key}'. Use {string.Join(", ", Attributes.Concat(options))}.");
            }
            foreach (string key in new[] { "min", "max" })
            {
                string text = Text(key);
                if (text == null) continue;
                if (root == "date")
                {
                    if (!Dates.TryRead(text, out _)) yield return new RuleProblem(key, $"{key} on {owner} must be a date, such as 2020-01-01.");
                    continue;
                }
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || (!numeric && (n < 0 || n != Math.Floor(n))))
                    yield return new RuleProblem(key, $"{key} on {owner} must be {(numeric ? "a number" : "a whole number (a length or a count)")}, such as {key}: {(key == "min" ? 0 : 100)}.");
            }
            if (root == "password" && (OneOf != null || Not != null))
            {
                yield return new RuleProblem(OneOf != null ? "one_of" : "not", $"{owner} is a password, so it can't list values with one_of or not: a password is never compared with other values.");
            }
            else
            {
                foreach (string key in new[] { "one_of", "not" })
                {
                    if (!(Options.TryGetValue(key, out object listed) && listed is List<object> items)) continue;
                    List<string> wrong = items.Where(item => !ItemFits(root, item)).Select(item => item is string t ? "'" + t + "'" : Values.ToStr(item)).ToList();
                    if (wrong.Count == 0) continue;
                    yield return new RuleProblem(key, $"{key} on {owner} lists {Join(wrong)}, which {(wrong.Count == 1 ? "isn't" : "aren't")} {ValueWords(root, wrong.Count)}. "
                        + $"{owner} is made from {root}, so every value in {key} must be one.");
                }
            }
            if (Pattern != null && numeric && !PatternCanMatchNumber(Pattern, root))
                yield return new RuleProblem("pattern", $"pattern {PatternText} on {owner} never matches {ValueWords(root, 1)}'s text (digits, with - for a negative number), so no {owner} could be made.");
            if (Text("v") is string v && v is not ("4" or "8" or "any") && !(int.TryParse(v, out int version) && version is >= 1 and <= 8))
                yield return new RuleProblem("v", $"v on {owner} must be a UUID version from 1 to 8, or any.");
            if (Text("algorithm") is string a && a.ToLowerInvariant() is not ("argon2id" or "bcrypt")) yield return new RuleProblem("algorithm", $"algorithm on {owner} must be argon2id or bcrypt.");
            if (Options.TryGetValue("domains", out object d) && d is not List<object>) yield return new RuleProblem("domains", $"domains on {owner} must be a list, such as domains: ['example.com'].");
            if (root == "money" && Options.TryGetValue("rates", out object rates) && MoneyType.RatesProblem(rates) is string ratesProblem) yield return new RuleProblem("rates", ratesProblem);
        }

        /// <summary>
        /// Every problem with the rules written on a type made from one built-in type whose root is <paramref name="root"/>:
        /// one_of and not lists that aren't plain values, a pattern that isn't a regular expression, and then
        /// <see cref="Problems"/>. <paramref name="raw"/> gives a rule's written text, or null. The runtime and the editor
        /// both check a declaration with this.
        /// </summary>
        public static IEnumerable<RuleProblem> DeclarationProblems(Func<string, string> raw, string root, string owner)
        {
            var options = new List<KeyValuePair<string, object>>();
            var problems = new List<RuleProblem>();
            foreach (string name in Attributes)
            {
                string text = raw(name);
                if (text == null) continue;
                if (name is "one_of" or "not")
                {
                    if (PlainItems(text) is not List<object> items)
                    {
                        problems.Add(new RuleProblem(name, ListProblem(name, text)));
                        continue;
                    }
                    options.Add(new KeyValuePair<string, object>(name, items));
                    continue;
                }
                options.Add(new KeyValuePair<string, object>(name, text));
            }
            TypeRules rules = FromOptions(options, out string error);
            if (error != null) problems.Add(new RuleProblem("pattern", error));
            if (rules != null) problems.AddRange(rules.Problems(root, owner));
            return problems;
        }

        /// <summary>Why a one_of or not list can't be read: the parser's reason, such as a missing comma.</summary>
        internal static string ListProblem(string name, string text)
        {
            ParseResult parsed = ExpressionParser.ParseExpression((text ?? string.Empty).Trim());
            if (parsed.Success)
                return $"{name} must list plain values (numbers, text and words), not variables or calls, such as {name}: [a, b].";
            string reason = parsed.Errors.FirstOrDefault() is { } first ? " " + first.Message : string.Empty;
            return $"{name} must list plain values, separated by commas: {name}: [a, b].{reason}";
        }

        private static string Join(List<string> items) =>
            items.Count == 1 ? items[0] : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];

        /// <summary>A value of the root type, in words: "an int", "dates".</summary>
        private static string ValueWords(string root, int count)
        {
            string word = root switch { "number" or "float" => "number", _ => root };
            if (count != 1) return word + "s";
            return ("aeiou".Contains(word[0]) ? "an " : "a ") + word;
        }

        /// <summary>
        /// True when a one_of or not item can be a value of the root type. Quoted text counts when it reads as one
        /// ('42' for an int, 'gb' for a country), as it does when a value is made.
        /// </summary>
        internal static bool ItemFits(string root, object item)
        {
            // null is listed to allow (or rule out) a missing value: one_of: [1, null].
            if (item == null) return true;
            switch (root)
            {
                case "int" or "float" or "number":
                {
                    double n;
                    if (item is double number) n = number;
                    else if (item is string text && double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)) n = parsed;
                    else return false;
                    return root != "int" || n == Math.Floor(n);
                }
                case "bool":
                    return item is bool || item is string b && b.Trim() is "true" or "false";
                case "date":
                    return item is string date && Dates.TryRead(date, out _);
                default:
                    return !KScript.Metadata.NativeTypes.IsNative(root) || root == "password" || SemanticTypes.TryConvert(root, item, out _, out _);
            }
        }

        /// <summary>
        /// True when a pattern matches the text of some number: a regex the value's text must match, on a number
        /// type, that only matches letters makes a type no value fits. Tries digits of every length with each leading
        /// digit, signed and not, and decimals for numbers that aren't ints.
        /// </summary>
        private static bool PatternCanMatchNumber(RegexValue pattern, string root)
        {
            IEnumerable<string> Samples()
            {
                yield return "0";
                for (int length = 1; length <= 19; length++)
                {
                    for (char lead = '0'; lead <= '9'; lead++)
                    {
                        foreach (char rest in "019")
                        {
                            string digits = lead + new string(rest, length - 1);
                            yield return digits;
                            yield return "-" + digits;
                            if (root != "int")
                            {
                                yield return digits + ".5";
                                yield return digits + ".25";
                            }
                        }
                    }
                }
            }
            try
            {
                return Samples().Any(sample => pattern.Regex.IsMatch(sample));
            }
            catch (RegexMatchTimeoutException)
            {
                return true;
            }
        }
    }

    /// <summary>A problem with one rule of a type, such as a one_of value that isn't of the type's base.</summary>
    public readonly record struct RuleProblem(string Rule, string Message);

    /// <summary>
    /// A type made from one other type plus rules: <c>type Age with [int] { min: 0; max: 150 }</c>. Its values are
    /// values of the base type (an Age is a number), so it works anywhere the base type does.
    /// </summary>
    public sealed class RefinedType : IKObject, IDeclaredType, Dependencies.IDeclaredSource
    {
        private readonly IReadOnlyDictionary<string, MarkupElement> methods;

        internal RefinedType(string name, TypeRef baseType, TypeRules rules, string description, Scope closure, Module module,
            IReadOnlyDictionary<string, MarkupElement> methods = null)
        {
            Name = name;
            Base = baseType;
            Rules = rules;
            Description = description;
            Closure = closure;
            Module = module;
            this.methods = methods;
            if (baseType.ListDepth == 0 && !baseType.IsBuiltIn)
            {
                BaseRefinement = baseType.Args != null ? baseType.Refined(closure, module) : baseType.Inline as RefinedType;
                if (BaseRefinement == null && closure != null && closure.TryGet(baseType.Name, out object parent))
                    BaseRefinement = parent as RefinedType;
            }
            HasMethods = methods?.Count > 0 || BaseRefinement?.HasMethods == true;
            Computing = rules.Computed != null ? this : BaseRefinement?.Computing;
            if (!HasMethods && Computing == null && rules.Normalize == null && rules.Validators.Count == 0 && baseType.Args == null && baseType.ListDepth == 0 && !baseType.Optional)
                StaticStringRoot = baseType.IsBuiltIn && baseType.Name == "string" ? this : (baseType.Inline as RefinedType)?.StaticStringRoot;
        }

        public string Name { get; }
        public TypeRef Base { get; }
        public TypeRules Rules { get; }
        public string Description { get; }

        internal Scope Closure { get; }
        internal int? DeclarationOffset { get; init; }

        /// <summary>Where it was declared, so reaching it can be recorded (see <see cref="Dependencies.DependencyTrace"/>).</summary>
        Module Dependencies.IDeclaredSource.DeclaredIn => DeclarationOffset == null ? null : Module;
        int Dependencies.IDeclaredSource.DeclaredAt => DeclarationOffset ?? 0;

        internal Module Module { get; }
        internal RefinedType BaseRefinement { get; }
        internal bool HasMethods { get; }
        internal IReadOnlyList<TypeCatch> Catches { get; set; } = Array.Empty<TypeCatch>();

        /// <summary>
        /// The names of the types to try, in order, when a value of this type is made: <c>variants: [NumberEntry, MultiplierEntry]</c>.
        /// Empty for a type without variants. Each is made directly from this type (see <see cref="KScript.Metadata.TypeVariants"/>).
        /// </summary>
        internal IReadOnlyList<string> VariantNames { get; init; } = Array.Empty<string>();

        /// <summary>True for a type its base lists as a variant: its values keep it as their type wherever they go.</summary>
        internal bool IsVariant => BaseRefinement != null && BaseRefinement.VariantNames.Contains(Name);

        /// <summary>
        /// The type whose <c>value:</c> rule gives what a value of this type reads as: this one's own, else the nearest type
        /// it is made from that has one. Null when its values read as themselves.
        /// </summary>
        internal RefinedType Computing { get; }

        /// <summary>
        /// True when a value of this type is kept as a <see cref="RefinedValue"/>: it has methods, is a variant, or reads
        /// as something its value: rule works out, so it can be passed on without being checked as that result.
        /// </summary>
        internal bool KeepsType => HasMethods || IsVariant || Computing != null;

        private RefinedType[] variants;

        /// <summary>
        /// The variant types, in the order written. They are found the first time a value is made rather than when this
        /// type is declared, so a variant can be declared after its parent, in the same file or another project file.
        /// </summary>
        internal IReadOnlyList<RefinedType> Variants(Interpreter interpreter)
        {
            if (variants != null) return variants;
            var found = new RefinedType[VariantNames.Count];
            for (int i = 0; i < found.Length; i++) found[i] = interpreter.FindVariant(this, VariantNames[i]);
            return variants = found;
        }

        internal bool IsA(RefinedType other)
        {
            for (RefinedType type = this; type != null; type = type.BaseRefinement)
                if (type == other) return true;
            return false;
        }

        /// <summary>Look up a method together with the declaration that supplies its lexical scope and module.</summary>
        internal bool TryFindMethod(string name, out RefinedType owner, out MarkupElement method)
        {
            for (owner = this; owner != null; owner = owner.BaseRefinement)
            {
                if (owner.methods != null && owner.methods.TryGetValue(name, out method)) return true;
            }
            method = null;
            return false;
        }
        /// <summary>The terminal string declaration when every rule in the chain is independent of script state.</summary>
        internal RefinedType StaticStringRoot { get; }

        public string TypeName => "type";

        public string ToText() => Name;

        public bool TryGetMember(string name, out object value)
        {
            value = name switch
            {
                "name" => Name,
                "base" => Base.ToString(),
                "description" => Description,
                _ => null,
            };
            return value != null || name == "description";
        }

        public bool TryCallMethod(CallContext call, string name, out object result)
        {
            switch (name)
            {
                case "from":
                    throw new KScriptException($"->from() is gone: call the type to make a value of it, {Name}($value).", ErrorTypes.Retired);
                case "check":
                    result = Shapes.Problems(call.Interpreter, call.Arg(0), TypeRef.Of(this), Closure, Module);
                    return true;
                default:
                    result = null;
                    return false;
            }
        }

        /// <summary>The built-in type at the bottom of the <c>with</c> chain, such as int or handle. Lists give "list".</summary>
        internal string Root() => Base.Root(Closure);
    }
}

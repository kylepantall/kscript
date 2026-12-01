using KScript.Syntax.Grammar;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// The caret matrix for every operator in <see cref="OperatorTable"/>, generated so a new operator can't ship
    /// without it. Each maths operator, comparison and assignment is written in every spacing (none, one space, a space
    /// on one side only, several spaces, a tab, wrapped onto the next line), and at each the editor must report no
    /// error, hover the operator, and show values after it as VS Code would. A space inside a two-character operator
    /// (<c>* *</c>, <c>&lt; =</c>) is an error with a fix that removes it.
    /// </summary>
    public static class OperatorScenarios
    {
        private const string File = "lib/scratch.kscript";

        /// <summary>Numbers and a text, so suggestions after an operator can be checked for the numbers first.</summary>
        private const string Values = "minutes = 135\nhours = 2\nheadline = 'Hi'\n";

        /// <summary>The spacings each operator is written in: a name, the text before the operator and the text after it.</summary>
        public static readonly (string Name, string Before, string After)[] Spacings =
        {
            ("tight", string.Empty, string.Empty),
            ("spaced", " ", " "),
            ("space-before", " ", string.Empty),
            ("space-after", string.Empty, " "),
            ("wide", "   ", "   "),
            ("tab", "\t", "\t"),
            ("wrapped", " ", "\n  "),
        };

        private static EditorScenario Script(string id, string body, EditorCheck check) => new EditorScenario(id, File, null, Values + body + "\n", check);

        /// <summary>The operators a value sits on each side of: maths, comparisons and equality.</summary>
        public static IEnumerable<OperatorInfo> Binary =>
            OperatorTable.All.Where(o => !o.Word && o.Kind is OperatorKind.Arithmetic or OperatorKind.Comparison or OperatorKind.Equality);

        /// <summary>The assignments that apply an operator: <c>+= -= ...</c>.</summary>
        public static IEnumerable<OperatorInfo> Compound => OperatorTable.All.Where(o => o.Applies != null);

        private static string Name(string op) => string.Concat(op.Select(c => c switch
        {
            '+' => "plus", '-' => "minus", '*' => "star", '/' => "slash", '%' => "percent", '<' => "lt", '>' => "gt",
            '=' => "eq", '!' => "bang", '?' => "q", '.' => "dot", '~' => "tilde", '&' => "amp", '|' => "bar", '^' => "caret",
            _ => "x",
        }));

        public static IEnumerable<EditorScenario> All()
        {
            foreach (OperatorInfo op in Binary)
            {
                string id = "op-" + Name(op.Text);
                foreach ((string spacing, string before, string after) in Spacings)
                {
                    string written = "$minutes" + before + op.Text + after + "$hours";
                    yield return Script($"{id}-{spacing}-clean", $"echo {written}‸", ReportsNoErrors());
                    // VS Code asks for the hover of the character under the pointer: the operator's first one.
                    yield return Script($"{id}-{spacing}-hover", $"echo $minutes{before}‸{op.Text}{after}$hours", Hovers(op.Summary.Substring(0, 12)));
                    if (after.Length > 0 && !after.Contains('\n'))
                    {
                        // A space or tab after the operator: VS Code asks again on the space (Ctrl+Space for a tab).
                        string trigger = after.EndsWith(' ') ? " " : null;
                        // Maths and comparisons list the left side's type first: the two numbers before the text.
                        EditorCheck shows = op.Kind == OperatorKind.Equality ? ShowsAfterTyping(trigger, "$minutes", "$hours", "$headline") : ShowsFirst(trigger, "$hours", "$minutes");
                        yield return Script($"{id}-{spacing}-suggests", $"echo $minutes{before}{op.Text}{after}‸", shows);
                    }
                    if (after.Length == 0)
                    {
                        // Ctrl+Space straight after the operator.
                        yield return Script($"{id}-{spacing}-ctrl-space", $"echo $minutes{before}{op.Text}‸", ShowsAfterTyping(null, "$minutes", "$hours"));
                    }
                }
                foreach (EditorScenario split in Splits(op.Text, (left, right) => $"echo $minutes {left} {right}‸ $hours"))
                {
                    yield return split;
                }
            }

            foreach (OperatorInfo op in Compound)
            {
                string id = "op-" + Name(op.Text);
                string value = op.Text == "??=" ? "5" : "$hours";
                foreach ((string spacing, string before, string after) in Spacings)
                {
                    string assign = "minutes" + before + op.Text + after + value;
                    yield return Script($"{id}-{spacing}-clean", $"{assign}‸\necho $minutes", ReportsNoErrors());
                    yield return Script($"{id}-{spacing}-hover", $"minutes{before}‸{op.Text}{after}{value}\necho $minutes", Hovers(op.Summary.Substring(0, 12)));
                }
                foreach (EditorScenario split in Splits(op.Text, (left, right) => $"minutes {left} {right}‸ {value}\necho $minutes"))
                {
                    yield return split;
                }
            }
        }

        /// <summary>Chains of comparisons in every spacing: one way is clean, both ways and == chains are errors.</summary>
        public static IEnumerable<EditorScenario> Chains()
        {
            foreach ((string spacing, string b, string a) in Spacings)
            {
                string id = "op-chain-" + spacing;
                yield return Script($"{id}-up", $"echo 0{b}<={a}$minutes{b}<{a}200‸", ReportsNoErrors());
                yield return Script($"{id}-down", $"echo 200{b}>{a}$minutes{b}>={a}$hours{b}>{a}0‸", ReportsNoErrors());
                yield return Script($"{id}-hover", $"echo 0{b}<={a}$minutes{b}‸<{a}200", Hovers("Less than"));
                yield return Script($"{id}-both-ways", $"echo 0{b}<{a}$minutes{b}>‸{a}1", ReportsError("A chain of comparisons goes one way"));
                yield return Script($"{id}-equality", $"echo $minutes{b}=={a}$hours{b}==‸{a}true", ReportsError("'==' can't follow another comparison"));
                if (a == " ")
                {
                    yield return Script($"{id}-suggests", $"echo 0{b}<={a}$minutes{b}<{a}‸", ShowsFirst(" ", "$hours", "$minutes"));
                }
            }
        }

        /// <summary>Ranges with and without their end, in every spacing: clean, and hover shows where each one stops.</summary>
        public static IEnumerable<EditorScenario> Ranges()
        {
            foreach ((string spacing, string b, string a) in Spacings)
            {
                string id = "op-range-" + spacing;
                yield return Script($"{id}-inclusive-clean", $"for day in 1{b}..={a}$hours {{\n  echo $day\n}}‸", ReportsNoErrors());
                yield return Script($"{id}-inclusive-hover", $"echo 1{b}‸..={a}10 step 3", Hovers("Here: 1 to 10, 4 values"));
                yield return Script($"{id}-exclusive-hover", $"echo 1{b}‸..{a}10 step 3", Hovers("Here: 1 to 7, 3 values"));
                yield return Script($"{id}-plus-one", $"for day in 1{b}..‸{a}$hours + 1 {{\n  echo $day\n}}",
                    Expect.All(Reports("KS6024", message: $"Write 1{b}..={a}$hours"), Offers("Use ..=")));
            }
            foreach (EditorScenario split in Splits("..=", (left, right) => $"echo 1 {left} {right}‸ 10"))
            {
                yield return split;
            }
        }

        /// <summary>
        /// Operators from other languages, in every spacing: each is an error that names what KScript writes, with a
        /// fix where one word replaces it. Also ->bits() itself: completion, hover and its errors.
        /// </summary>
        public static IEnumerable<EditorScenario> Foreign()
        {
            foreach ((string spacing, string b, string a) in Spacings.Where(s => !s.After.Contains('\n')))
            {
                string id = "op-foreign-" + spacing;
                yield return Script($"{id}-and", $"echo $minutes{b}&‸{a}$hours", Expect.All(ReportsError("'&' isn't an operator in KScript"), Offers("Change to and")));
                yield return Script($"{id}-or", $"echo $minutes{b}|‸{a}$hours", Expect.All(ReportsError("'|' isn't an operator between two values"), Offers("Change to or")));
                yield return Script($"{id}-shift-left", $"echo $minutes{b}<<‸{a}2", ReportsError("Move the bits left with $a->bits(shift: 2)"));
                yield return Script($"{id}-shift-right", $"echo $minutes{b}>>‸{a}2", ReportsError("Move the bits right with $a->bits(shift: -2)"));
                yield return Script($"{id}-caret", $"echo $minutes{b}^‸{a}2", Expect.All(ReportsError("bits(xor: $b)"), Offers("Change to **")));
                yield return Script($"{id}-and-assigned", $"mask = $minutes{b}&‸{a}$hours\necho $mask", ReportsError("'&' isn't an operator in KScript"));
            }
        }

        /// <summary>The checks particular operators add, beyond the generated matrix.</summary>
        public static IEnumerable<EditorScenario> Particular() => new[]
        {
            // %% wraps round; the old ways of writing it are KS6021, with a fix.
            Script("op-wrap-old-sum", "echo ($minutes + 24) % 2‸4", Expect.All(Reports("KS6021", message: "Write $minutes %% 24"), Offers("Use %%"))),
            Script("op-wrap-old-sum-tight", "echo ($minutes+24)%2‸4", Expect.All(Reports("KS6021", message: "Write $minutes %% 24"), Offers("Use %%"))),
            Script("op-wrap-old-double", "echo (($minutes % 24) + 24) % 2‸4", Expect.All(Reports("KS6021", message: "Write $minutes %% 24"), Offers("Use %%"))),
            Script("op-wrap-old-index", "days = [1, 2, 3]\necho $days[($hours + 3) % 3‸]", Expect.All(Reports("KS6021", message: "Write $hours %% 3"), Offers("Use %%"))),
            Script("op-wrap-different-divisor", "echo ($minutes + 12) % 2‸4", DoesNotReport("KS6021")),
            Script("op-wrap-mod-clean", "echo $minutes %% 24‸", Expect.All(ReportsNoErrors(), DoesNotReport("KS6021"))),
            Script("op-mod-hover-negative", "echo $minutes ‸%% 24", Hovers("`-3 %% 12` is 9")),
            Script("op-mod-on-text", "echo $headline %% 2‸", Reports("KS5005", message: "'%%' needs a number here")),
            Script("op-mod-durations", "spare = -15m %% 1h‸\necho $spare", ReportsNoErrors()),
            // ~/ divides into whole numbers; // after a value is a comment (KS6022), with a fix.
            Script("op-div-hover", "echo $minutes ‸~/ 60", Hovers("`-7 ~/ 2` is -4")),
            Script("op-div-lone-tilde", "echo $minutes ~‸ 60", ReportsError("Did you mean ~/")),
            Script("op-div-comment-trap", "whole = $minutes /‸/ $hours\necho $whole", Expect.All(Reports("KS6022", message: "so $hours is never used"), Offers("Use ~/ for whole-number division"))),
            Script("op-div-comment-trap-tight", "whole = $minutes//60‸\necho $whole", Reports("KS6022", message: "so 60 is never used")),
            Script("op-div-comment-trap-tight-after", "whole = $minutes //60‸\necho $whole", Reports("KS6022")),
            Script("op-div-comment-trap-echo", "echo $minutes // $hou‸rs", Reports("KS6022")),
            Script("op-div-comment-shows-value", "whole = $minutes ~/ 60 // 2‸\necho $whole", DoesNotReport("KS6022")),
            Script("op-div-comment-explains", "whole = $minutes ~/ 60 // 2 because 60 fits twice‸\necho $whole", DoesNotReport("KS6022")),
            Script("op-div-comment-aligned", "whole = $minutes ~/ 60       // 2‸\necho $whole", DoesNotReport("KS6022")),
            Script("op-div-comment-own-line", "// 60‸\necho $minutes", DoesNotReport("KS6022")),
            Script("op-div-on-text", "echo $headline ~/ 2‸", Reports("KS5005", message: "'~/' needs a number here")),
            Script("op-div-durations", "episodes = 2h10m ~/ 25m\necho $episodes + 1‸", ReportsNoErrors()),
            // ^ isn't power: an error with a fix that writes **.
            Script("op-caret-power", "echo $hours ^‸ 10", Expect.All(ReportsError("'^' isn't power in KScript"), Offers("Change to **"))),
            Script("op-caret-power-tight", "echo $hours^‸10", Expect.All(ReportsError("'^' isn't power in KScript"), Offers("Change to **"))),
            // A minus before a power is KS6023, with a fix for each meaning, in every spacing.
            Script("op-minus-power", "echo -$hours ** 2‸", Expect.All(Reports("KS6023", message: "so this is -($hours ** 2)"), Offers("Write -($hours ** 2)"), Offers("Write (-$hours) ** 2"))),
            Script("op-minus-power-tight", "echo -$hours**2‸", Expect.All(Reports("KS6023", message: "so this is -($hours ** 2)"), Offers("Write (-$hours) ** 2"))),
            Script("op-minus-power-spaced-minus", "echo - $hours ** 2‸", Reports("KS6023")),
            Script("op-minus-power-tab", "echo -$hours\t**\t2‸", Reports("KS6023")),
            Script("op-minus-power-number", "loss = -2 ** 2‸\necho $loss", Expect.All(Reports("KS6023", message: "so this is -(2 ** 2)"), Offers("Write (-2) ** 2"))),
            Script("op-minus-power-in-brackets", "echo (-$hours ** 2)‸", Reports("KS6023")),
            Script("op-minus-power-keeps", "echo -($hours ** 2)‸", Expect.All(ReportsNoErrors(), DoesNotReport("KS6023"))),
            Script("op-minus-power-keeps-spaced", "echo - ( $hours ** 2 )‸", DoesNotReport("KS6023")),
            Script("op-minus-power-flips", "echo (-$hours) ** 2‸", Expect.All(ReportsNoErrors(), DoesNotReport("KS6023"))),
            Script("op-minus-power-subtracts", "echo $minutes - $hours ** 2‸", DoesNotReport("KS6023")),
            // Chains: brackets stop one, durations chain, and ->between() names the chain to write.
            Script("op-chain-bracketed", "echo (0 < $minutes) == true‸", ReportsNoErrors()),
            Script("op-chain-durations", "echo 0m < 90m <= 2h‸", ReportsNoErrors()),
            Script("op-chain-in", "echo $hours < 3 in [true]‸", ReportsNoErrors()),
            Script("op-chain-between-gone", "echo $minutes->betw‸een(1, 200)", ReportsError("1 <= $n <= 10")),
            // ..= takes in the end; the + 1 way of writing it is KS6024, but only where the two agree.
            Script("op-range-hover-empty", "echo 5 ‸..= 1 step 1", Hovers("This range is empty")),
            Script("op-range-hover-one", "echo 3 ‸..= 3", Hovers("Here: just 3")),
            Script("op-range-hover-down", "echo 5 ‸..= 1", Hovers("Here: 5 to 1, 5 values")),
            Script("op-range-hover-fraction", "echo 0 ‸..= 1 step 0.1", Hovers("Here: 0 to 1, 11 values")),
            Script("op-range-plus-one-bracketed", "echo 0..($hours + 1)‸", Expect.All(Reports("KS6024", message: "Write 0..=$hours"), Offers("Use ..="))),
            Script("op-range-plus-one-step", "echo 0..$hours + 1 step 2‸", DoesNotReport("KS6024")),
            Script("op-range-plus-one-fraction", "echo 0.5..$hours + 1‸", DoesNotReport("KS6024")),
            Script("op-range-plus-two", "echo 0..$hours + 2‸", DoesNotReport("KS6024")),
            Script("op-range-dates", "start = '2026-12-01'->to_date()\nweek = $start..=$start + 6d\necho $week->count()‸", ReportsNoErrors()),
            // ->bits(): one step on a whole number's bits.
            Script("op-bits-clean", "mask = $minutes->bits(and: 12)\nflags = $mask->bits(shift: -2)->bits(invert)\necho $flags‸", ReportsNoErrors()),
            Script("op-bits-completes", "echo $minutes->bi‸", ShowsAfterTyping(null, "bits")),
            Script("op-bits-hover", "echo $minutes->bi‸ts(and: 12)", Hovers("keeps the bits both have")),
            Script("op-bits-two-of-group", "echo $minutes->bits(and: 1, or: 2)‸", ReportsError()),
            Script("op-bits-pipe-still-works", "echo [3, 1]->sort() |> join(', ')‸", ReportsNoErrors()),
            Script("op-bits-or-word", "echo $minutes > 1 or $hours > 1‸", ReportsNoErrors()),
            Script("op-minus-power-hover", "echo -$hours ‸** 2", Hovers("before a minus in front")),
        };

        /// <summary>Every way a space can split the operator into two that the lexer reads: each is an error with a fix.</summary>
        private static IEnumerable<EditorScenario> Splits(string op, Func<string, string, string> line)
        {
            for (int i = 1; i < op.Length; i++)
            {
                string left = op.Substring(0, i), right = op.Substring(i);
                if (OperatorTable.Find(left) is not { Word: false } || OperatorTable.Find(right) is not { Word: false }) continue;
                yield return Script($"op-{Name(op)}-split-{i}", line(left, right),
                    Expect.All(ReportsError($"Write '{op}' without the space"), Offers("Remove the space")));
            }
        }
    }
}

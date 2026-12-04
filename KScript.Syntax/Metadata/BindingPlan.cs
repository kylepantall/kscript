using System;
using System.Collections.Generic;
using System.Linq;

namespace KScript.Metadata
{
    /// <summary>One parameter, as binding sees it: its name, whether it must be given, and how a bare word on it reads.</summary>
    /// <remarks><paramref name="RawText"/>: how a bare word for this parameter is read as text: "handle" (<c>@kyle</c> too), "word", or null.</remarks>
    public sealed record BindingSlot(string Name, bool Required, bool Variadic = false, IReadOnlyCollection<string> Values = null, string RawText = null)
    {
        /// <summary>A member of a one-of group (<c>add|remove: file</c>), which a call passes by name only.</summary>
        public bool NamedOnly { get; init; }

        /// <summary>A callback written <c>fn(item)</c> in the parameter list, which a call passes in its place, never by name.</summary>
        public bool PositionalOnly { get; init; }

        public bool IsEnum => Values != null && Values.Count > 0;

        /// <summary>The value a bare word means here: one of the enum's values (ignoring case and spaces), the word itself for raw text, or null.</summary>
        public string Match(string word)
        {
            if (IsEnum) return Values.FirstOrDefault(v => string.Equals(v, word.Trim(), StringComparison.OrdinalIgnoreCase));
            return RawText != null && (RawText == "handle" || !word.StartsWith('@')) ? word : null;
        }

        /// <summary>A command's or method's parameter: required unless optional, variadic or in a group.</summary>
        public static BindingSlot From(ParameterInfo p) =>
            new BindingSlot(p.Name, !p.Optional && !p.Variadic && !p.InGroup, p.Variadic, p.Values.Count > 0 ? p.Values : null, p.RawText) { NamedOnly = p.InGroup, PositionalOnly = p.PositionalOnly };
    }

    /// <summary>How an argument is written.</summary>
    public enum ArgumentForm
    {
        /// <summary>A value in its place: <c>@f($x)</c>.</summary>
        Value,

        /// <summary>The value piped in (<c>$x |&gt; @f()</c>), which comes first.</summary>
        Piped,

        /// <summary>A bare word in its place: <c>downloads</c>, <c>recursive</c>, <c>not recursive</c>.</summary>
        Bare,

        /// <summary><c>name: value</c>, where the value may be a bare word (<c>on: blur</c>).</summary>
        Named,

        /// <summary>A value written after a named argument: it fills the first parameter still empty.</summary>
        Late,
    }

    /// <summary>
    /// One argument as written, without its value: its form, its name (<c>name:</c>) and, for a bare word, the word.
    /// A bare word written after a named one (<paramref name="AfterNamed"/>) can only be a flag or fill a free place.
    /// </summary>
    public readonly record struct ArgumentShape(ArgumentForm Form, string Name = null, string Word = null, bool Negated = false, bool AfterNamed = false)
    {
        public bool IsBare => Word != null;
    }

    /// <summary>What an argument turned out to be.</summary>
    public enum BindingRole
    {
        /// <summary>A value for its parameter, as written.</summary>
        Value,

        /// <summary>A bare word that is one of the parameter's values, or its raw text: <see cref="ArgumentBinding.Text"/>.</summary>
        Word,

        /// <summary>A bare word that names a parameter, which is true (false with not).</summary>
        Flag,

        /// <summary>A bare word the call reads itself (a column name: <c>->pluck(email)</c>).</summary>
        Kept,

        /// <summary>A bare word the caller reads as a literal of its own (a pattern type's word, a money value).</summary>
        Inferred,

        /// <summary>A name the signature doesn't have, kept for its variadic parameter.</summary>
        Rest,

        /// <summary>A bare word nothing claimed: see the plan's problems.</summary>
        Unclaimed,
    }

    /// <summary>Where one argument goes: its parameter (or -1), what it is, and the position it takes in the call.</summary>
    public sealed record ArgumentBinding(int Argument, int Slot, int Position, BindingRole Role, string Text = null);

    /// <summary>Why a call doesn't fit a signature.</summary>
    public enum BindingProblemKind
    {
        /// <summary>A bare word that isn't a value of its parameter, a flag, or a literal.</summary>
        NotAValue,

        /// <summary>More arguments in their places than the signature takes.</summary>
        TooMany,

        /// <summary>A value in the place of a group's member, which is passed by name.</summary>
        NamedOnly,

        /// <summary>A name the signature doesn't have.</summary>
        UnknownName,

        /// <summary>A callback given by name (<c>->map(fn: ...)</c>), which is passed in its place.</summary>
        PositionalOnly,

        /// <summary>A parameter given twice.</summary>
        GivenTwice,

        /// <summary>A value after the named ones with no parameter left for it.</summary>
        NoSlotLeft,

        /// <summary>A required parameter with no value.</summary>
        Missing,
    }

    /// <summary>
    /// One problem: the argument it is at (-1 for the call), the parameter it concerns (-1 for none), and for a parameter
    /// given twice, the argument that gave it first and whether that was in its place.
    /// </summary>
    public sealed record BindingProblem(BindingProblemKind Kind, int Argument, int Slot, string Name = null)
    {
        /// <summary>For <see cref="BindingProblemKind.GivenTwice"/>: the argument that gave it first, or -1.</summary>
        public int First { get; init; } = -1;

        /// <summary>For <see cref="BindingProblemKind.GivenTwice"/>: the first was in its place (argument N).</summary>
        public bool FirstInPlace { get; init; }

        /// <summary>For <see cref="BindingProblemKind.GivenTwice"/>: the second was a flag (a bare word).</summary>
        public bool AsFlag { get; init; }

        /// <summary>For <see cref="BindingProblemKind.TooMany"/>: how many were given in their places.</summary>
        public int Count { get; init; }
    }

    /// <summary>What the binder may do besides the plain rules.</summary>
    public sealed class BindingOptions
    {
        /// <summary>Bare words are kept for the call to read (KScript.Data's column names) where no enum claims them.</summary>
        public bool KeepBare { get; init; }

        /// <summary>Extra arguments in their places are allowed (lambdas are often given more than they use).</summary>
        public bool Lenient { get; init; }

        /// <summary>
        /// True when the bare word at argument index (first) can be read as a literal of its own for the parameter at
        /// slot index (second, -1 for none): a pattern type's word, a money value. Null: never.
        /// </summary>
        public Func<int, int, bool> Infers { get; init; }
    }

    /// <summary>
    /// Matches a call's arguments to a signature's parameters, without their values: the one algorithm the runtime
    /// binds with and the editor checks with. Arguments in their places fill parameters in order; each
    /// <c>name: value</c> fills the parameter of that name; a bare word is one of its parameter's values (an enum's,
    /// or raw text), a flag (<c>recursive</c>, <c>not recursive</c>), or a literal the caller reads; values written
    /// after named ones fill the parameters still empty. The runtime converts the values afterwards; the editor reports
    /// the problems.
    /// </summary>
    public sealed class BindingPlan
    {
        private BindingPlan(IReadOnlyList<ArgumentBinding> bindings, IReadOnlyList<BindingProblem> problems)
        {
            Bindings = bindings;
            Problems = problems;
        }

        /// <summary>Where each argument goes, in the order the arguments were given.</summary>
        public IReadOnlyList<ArgumentBinding> Bindings { get; }

        /// <summary>Every problem, in the order binding meets them; the runtime reports the first.</summary>
        public IReadOnlyList<BindingProblem> Problems { get; }

        public bool Fits => Problems.Count == 0;

        /// <summary>The binding of the argument at <paramref name="argument"/>.</summary>
        public ArgumentBinding Of(int argument) => Bindings.First(b => b.Argument == argument);

        /// <summary>
        /// The order to try signatures in: those that know every name the call uses (named arguments and bare words),
        /// or end in a variadic parameter, first; the others after, so a problem comes from the closest one.
        /// </summary>
        public static IEnumerable<int> Order(IReadOnlyList<IReadOnlyList<BindingSlot>> signatures, IReadOnlyList<ArgumentShape> args)
        {
            List<string> names = args.Where(a => a.Form == ArgumentForm.Named).Select(a => a.Name)
                .Concat(args.Where(a => a.Form == ArgumentForm.Bare).Select(a => a.Word)).ToList();
            return Enumerable.Range(0, signatures.Count)
                .OrderBy(i => names.All(n => signatures[i].Any(s => !s.Variadic && s.Name == n)) || signatures[i].Any(s => s.Variadic) ? 0 : 1);
        }

        /// <summary>The plan for the first signature, in <see cref="Order"/>, that the call fits; otherwise for the first tried.</summary>
        public static (int Signature, BindingPlan Plan) Choose(IReadOnlyList<IReadOnlyList<BindingSlot>> signatures, IReadOnlyList<ArgumentShape> args, BindingOptions options = null)
        {
            (int, BindingPlan) first = (-1, null);
            foreach (int i in Order(signatures, args))
            {
                BindingPlan plan = Make(signatures[i], args, options);
                if (plan.Fits) return (i, plan);
                if (first.Item2 == null) first = (i, plan);
            }
            return first;
        }

        private static int FindSlot(IReadOnlyList<BindingSlot> slots, Func<BindingSlot, bool> match)
        {
            for (int i = 0; i < slots.Count; i++)
                if (match(slots[i])) return i;
            return -1;
        }

        /// <summary>Binds the arguments to one signature's parameters.</summary>
        public static BindingPlan Make(IReadOnlyList<BindingSlot> slots, IReadOnlyList<ArgumentShape> args, BindingOptions options = null)
        {
            options ??= new BindingOptions();
            var bindings = new ArgumentBinding[args.Count];
            var problems = new List<BindingProblem>();
            int Index(string name) => FindSlot(slots, s => !s.Variadic && s.Name == name);
            int variadic = FindSlot(slots, s => s.Variadic);
            int SlotAt(int position) => position < slots.Count ? position : variadic;
            // An enum's parameter takes only its values, never a literal read another way.
            bool Infers(int argument, int slot) => !(slot >= 0 && slots[slot].IsEnum) && options.Infers?.Invoke(argument, slot) == true;

            var positional = new List<int>();
            var named = new List<(int Argument, string Name, bool Flag)>();
            var late = new List<int>();

            // Values and bare words in their places: a bare word is one of its parameter's values, else a flag.
            for (int i = 0; i < args.Count; i++)
            {
                ArgumentShape a = args[i];
                if (a.Form == ArgumentForm.Named) continue;
                if (a.Form == ArgumentForm.Late || a.Form == ArgumentForm.Bare && a.AfterNamed)
                {
                    late.Add(i);
                    continue;
                }
                int at = positional.Count;
                if (a.Form != ArgumentForm.Bare)
                {
                    bindings[i] = new ArgumentBinding(i, SlotAt(at), at, BindingRole.Value);
                    positional.Add(i);
                    continue;
                }
                int slot = SlotAt(at);
                BindingSlot s = slot >= 0 ? slots[slot] : null;
                string word = !a.Negated ? s?.Match(a.Word) : null;
                if (word != null)
                    bindings[i] = new ArgumentBinding(i, slot, at, BindingRole.Word, word);
                else if (options.KeepBare && !a.Negated && s != null && !s.IsEnum)
                    bindings[i] = new ArgumentBinding(i, slot, at, BindingRole.Kept);
                else if (Index(a.Word) >= 0)
                {
                    named.Add((i, a.Word, true));
                    continue;
                }
                else if (Infers(i, slot))
                    bindings[i] = new ArgumentBinding(i, slot, at, BindingRole.Inferred);
                else
                {
                    problems.Add(new BindingProblem(BindingProblemKind.NotAValue, i, slot, a.Word));
                    // It is still the value given for this place, so the call isn't also told it needs one.
                    bindings[i] = new ArgumentBinding(i, slot, at, BindingRole.Unclaimed);
                }
                positional.Add(i);
            }

            // Named arguments whose value is a bare word: one of the parameter's values, or a literal.
            var namedRoles = new Dictionary<int, (BindingRole Role, string Text)>();
            for (int i = 0; i < args.Count; i++)
            {
                ArgumentShape a = args[i];
                if (a.Form != ArgumentForm.Named) continue;
                named.Add((i, a.Name, false));
                if (!a.IsBare)
                {
                    namedRoles[i] = (BindingRole.Value, null);
                    continue;
                }
                int index = Index(a.Name);
                BindingSlot s = index >= 0 ? slots[index] : null;
                string word = !a.Negated ? s?.Match(a.Word) : null;
                if (word == null && options.KeepBare && (index < 0 ? variadic >= 0 : !s.IsEnum))
                    namedRoles[i] = (BindingRole.Kept, null);
                else if (word != null)
                    namedRoles[i] = (BindingRole.Word, word);
                else if (Infers(i, index))
                    namedRoles[i] = (BindingRole.Inferred, null);
                else
                {
                    problems.Add(new BindingProblem(BindingProblemKind.NotAValue, i, index, a.Word));
                    namedRoles[i] = (BindingRole.Unclaimed, null);
                }
            }

            if (!options.Lenient && variadic < 0 && positional.Count > slots.Count)
                problems.Add(new BindingProblem(BindingProblemKind.TooMany, -1, -1) { Count = positional.Count });

            int namedOnly = FindSlot(slots, s => s.NamedOnly);
            if (namedOnly >= 0 && positional.Count > namedOnly)
                problems.Add(new BindingProblem(BindingProblemKind.NamedOnly, positional[namedOnly], namedOnly, slots[namedOnly].Name));

            // Each name fills its parameter, once.
            var filled = new Dictionary<int, int>();
            for (int p = 0; p < positional.Count; p++) filled[p] = positional[p];
            foreach ((int argument, string name, bool flag) in named)
            {
                int index = Index(name);
                (BindingRole role, string text) = flag ? (BindingRole.Flag, null) : namedRoles[argument];
                if (index < 0)
                {
                    if (variadic >= 0)
                    {
                        bindings[argument] = new ArgumentBinding(argument, -1, -1, flag ? BindingRole.Flag : role == BindingRole.Value ? BindingRole.Rest : role, text);
                        continue;
                    }
                    problems.Add(new BindingProblem(BindingProblemKind.UnknownName, argument, -1, name));
                    bindings[argument] = new ArgumentBinding(argument, -1, -1, role, text);
                    continue;
                }
                bindings[argument] = new ArgumentBinding(argument, index, index, role, text);
                if (slots[index].PositionalOnly && !flag)
                    problems.Add(new BindingProblem(BindingProblemKind.PositionalOnly, argument, index, name));
                if (filled.TryGetValue(index, out int first))
                {
                    problems.Add(new BindingProblem(BindingProblemKind.GivenTwice, argument, index, name)
                    {
                        First = first, FirstInPlace = index < positional.Count, AsFlag = flag,
                    });
                    continue;
                }
                filled[index] = argument;
            }

            // Values after the named ones fill the parameters still empty, in order.
            foreach (int i in late)
            {
                ArgumentShape a = args[i];
                if (a.IsBare && Index(a.Word) is int flag && flag >= 0)
                {
                    bindings[i] = new ArgumentBinding(i, flag, flag, BindingRole.Flag);
                    if (filled.TryGetValue(flag, out int first))
                        problems.Add(new BindingProblem(BindingProblemKind.GivenTwice, i, flag, a.Word) { First = first });
                    else
                        filled[flag] = i;
                    continue;
                }
                int free = 0;
                while (filled.ContainsKey(free)) free++;
                int slot = SlotAt(free);
                BindingSlot target = slot >= 0 ? slots[slot] : null;
                BindingRole role = BindingRole.Value;
                string text = null;
                if (a.IsBare)
                {
                    text = !a.Negated ? target?.Match(a.Word) : null;
                    role = text != null ? BindingRole.Word : Infers(i, slot) ? BindingRole.Inferred : BindingRole.Unclaimed;
                    if (role == BindingRole.Unclaimed) problems.Add(new BindingProblem(BindingProblemKind.NotAValue, i, slot, a.Word));
                }
                if (target?.NamedOnly == true)
                    problems.Add(new BindingProblem(BindingProblemKind.NamedOnly, i, slot, target.Name));
                if (target == null && !options.Lenient)
                    problems.Add(new BindingProblem(BindingProblemKind.NoSlotLeft, i, -1));
                bindings[i] = new ArgumentBinding(i, slot, free, role, text);
                filled[free] = i;
            }

            for (int s = 0; s < slots.Count; s++)
                if (slots[s].Required && !filled.ContainsKey(s))
                    problems.Add(new BindingProblem(BindingProblemKind.Missing, -1, s, slots[s].Name));

            return new BindingPlan(bindings, problems);
        }
    }
}

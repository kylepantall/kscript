using KScript.Syntax.Text;

namespace KScript.Runtime
{
    /// <summary>
    /// The value of <c>&lt;enum name="Size" values="small, medium, large" /&gt;</c>: a map from each name to itself, so
    /// <c>Size.small</c> is 'small' and <c>'small' in Size</c> works. As a parameter type (<c>params="size: Size"</c>)
    /// it limits the argument to those values, which calls may then write bare: <c>@pack(large)</c>.
    /// </summary>
    public sealed class EnumType : Dictionary<string, object>, IDeclaredType, Dependencies.IDeclaredSource
    {
        public EnumType(string name, IEnumerable<string> names) : base(StringComparer.Ordinal)
        {
            Name = name;
            foreach (string n in names) this[n] = n;
        }

        public string Name { get; }

        /// <summary><c>Size.huge</c> when Size has no huge: the run and the check say this.</summary>
        public static string NoMember(string type, string word, IReadOnlyCollection<string> words) =>
            $"{type} has no '{word}'. Use one of: {string.Join(", ", words)}.";

        /// <summary>What a value of it is, to finish "must be ...": <c>a Status</c>, or for a derived type <c>one of Post's fields</c>.</summary>
        public string Noun { get => noun ?? "a " + Name; init => noun = value; }

        private readonly string noun;

        internal Module Module { get; init; }
        internal int? DeclarationOffset { get; init; }

        /// <summary>Where it was declared, so reaching it can be recorded (see <see cref="Dependencies.DependencyTrace"/>).</summary>
        Module Dependencies.IDeclaredSource.DeclaredIn => DeclarationOffset == null ? null : Module;
        int Dependencies.IDeclaredSource.DeclaredAt => DeclarationOffset ?? 0;

        public IReadOnlyList<string> Names => Keys.ToList();

        /// <summary>The enum value <paramref name="value"/> names, or an error naming the allowed values.</summary>
        public object Check(object value, string what)
        {
            if (value is DotMember { Node.IsBareDot: true } dot) value = dot.Node.DotName;
            value = KScript.Runtime.Values.Unwrap(value);
            if (value is string s)
            {
                string match = Keys.FirstOrDefault(k => string.Equals(k, s.Trim(), StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }
            string close = value is string text ? Spelling.Closest(text, Keys) : null;
            throw new KScriptException($"{what} must be {Noun}: {string.Join(", ", Keys)}. It was {KScript.Runtime.Values.Describe(value)}." + (close != null ? $" Did you mean {close}?" : string.Empty), ErrorTypes.Type);
        }
    }
}

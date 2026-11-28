using KScript.Runtime;
using KScript.Syntax;
using KScript.Syntax.Markup;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// The editor's view of types made from other types (see <see cref="DerivedTypes"/> for the rules): a lookup of
    /// <c>Post.fields</c>, <c>Post.title</c>, <c>Self.fields</c> or <c>draft|live</c> gives a symbol made for it, so
    /// every feature that reads a type by name (bare-word arguments, completion, hover, checks) works with them unchanged.
    /// <list type="bullet">
    /// <item>Field names and word unions are enums: the symbol's <see cref="Symbol.EnumValues"/> are the names.</item>
    /// <item>A field's type is the field's own type: an enum's symbol when the field is one, else a type whose records have the field's shape.</item>
    /// <item>A union of types is any value of them, so nothing is reported against it.</item>
    /// </list>
    /// </summary>
    internal sealed class DerivedTypeSymbols
    {
        private readonly DocumentAnalysis result;
        private readonly Dictionary<(string, MarkupElement), Symbol> made = new();

        internal DerivedTypeSymbols(DocumentAnalysis result, Func<List<string>, int, string> rawOf)
        {
            this.result = result;
            this.rawOf = rawOf;
        }

        /// <summary>How a bare word reads for the first of these types that reads one, from the checker.</summary>
        private readonly Func<List<string>, int, string> rawOf;

        /// <summary>The problem with a derived type, for the checker, or null when it is fine.</summary>
        internal string Problem(string name, int offset)
        {
            Lookup(name, offset, out string problem);
            return problem;
        }

        internal Symbol Lookup(string name, int offset) => Lookup(name, offset, out _);

        private Symbol Lookup(string name, int offset, out string problem)
        {
            problem = null;
            if (TypeRef.Parse(name) is not TypeRef type || !type.IsDerived || type.ListDepth > 0) return null;
            MarkupElement self = type.ToString().Contains("Self", StringComparison.Ordinal) ? EnclosingType(offset) : null;
            if (made.TryGetValue((name, self), out Symbol known))
            {
                problem = known.Description is { } d && d.StartsWith("!", StringComparison.Ordinal) ? d.Substring(1) : null;
                return problem == null ? known : null;
            }
            Symbol symbol;
            try
            {
                symbol = Make(type, offset, self);
            }
            catch (DerivedTypeException ex)
            {
                problem = ex.Message;
                made[(name, self)] = new Symbol { Name = name, Description = "!" + ex.Message };
                return null;
            }
            made[(name, self)] = symbol;
            return symbol;
        }

        private sealed class DerivedTypeException : Exception
        {
            public DerivedTypeException(string message) : base(message) { }
        }

        private Symbol Make(TypeRef type, int offset, MarkupElement self)
        {
            string name = type.ToString();
            if (type.ArgBase is { IsDerived: true } fieldsOf)
            {
                if (fieldsOf.Name.EndsWith(".fields", StringComparison.Ordinal))
                    return Enum(name, FieldNames(fieldsOf.Name, offset, self, type.Args, name), Head(fieldsOf.Name, offset, self));
                return FieldType(fieldsOf.Name, offset, self, name);
            }
            if (DerivedTypes.IsUnion(type.Name)) return Union(type.Name, offset);
            if (type.Name.EndsWith(".fields", StringComparison.Ordinal)) return Enum(name, FieldNames(type.Name, offset, self, null, name), Head(type.Name, offset, self));
            return FieldType(type.Name, offset, self, name);
        }

        private static Symbol Enum(string name, List<string> names, Symbol owner) => new Symbol
        {
            Name = name,
            Kind = SymbolKind.Constant,
            EnumValues = names,
            DeclarationSpan = owner?.DeclarationSpan ?? default,
            DeclaringElement = owner?.DeclaringElement,
            Shape = new TypeShape(KType.String),
            Noun = owner != null ? $"one of {owner.Name}'s fields" : "one of these words",
            Description = owner != null ? $"One of {owner.Name}'s fields: {string.Join(", ", names)}." : $"One of: {string.Join(", ", names)}.",
        };

        /// <summary><c>draft|live</c> is an enum of its words; with a type in it, any value of its members.</summary>
        private Symbol Union(string name, int offset)
        {
            var words = new List<string>();
            var memberTypes = new List<string>();
            bool types = false;
            foreach (string member in DerivedTypes.TopLevel(name, '|'))
            {
                if (DerivedTypes.QuotedWord(member) is string quoted)
                {
                    words.Add(quoted);
                    continue;
                }
                TypeRef t = TypeRef.Parse(member);
                if (t.IsSimple && !t.IsBuiltIn && !t.IsDerived && !IsType(t.Name, offset)) words.Add(t.Name);
                else
                {
                    types = true;
                    memberTypes.Add(member.Trim());
                    if (t.IsDerived && Problem(member.Trim(), offset) is string problem) throw new DerivedTypeException(problem);
                }
            }
            if (!types) return Enum(name, words, null);
            return new Symbol
            {
                Name = name,
                Kind = SymbolKind.Constant,
                Shape = new TypeShape(KType.Type) { Instance = TypeShape.Unknown },
                Noun = DerivedTypes.Or(DerivedTypes.TopLevel(name, '|').Select(m => m.Trim()).ToList()),
                RawText = words.Count > 0 ? "word" : rawOf?.Invoke(memberTypes, offset),
                Description = "Any one of: " + string.Join(", ", DerivedTypes.TopLevel(name, '|').Select(m => m.Trim())) + ".",
            };
        }

        private bool IsType(string name, int offset) =>
            result.RootScope.Innermost(offset).Lookup(name, offset) is Symbol s && (s.EnumValues != null || s.Shape.Type == KType.Type);

        /// <summary>The type or model a path starts at: a declared one, or Self.</summary>
        private Symbol Head(string path, int offset, MarkupElement self)
        {
            string head = path.Split('.')[0];
            if (head == "Self")
            {
                if (self == null) throw new DerivedTypeException("Self is only inside a model or type. Name the type instead: Post.fields.");
                head = self.GetAttributeValue("name")?.Trim();
            }
            Symbol symbol = result.RootScope.Innermost(offset).Lookup(head, offset);
            if (symbol == null) throw new DerivedTypeException($"Unknown type '{head}'.");
            if (symbol.Shape.Type != KType.Type || symbol.Shape.Instance == null || symbol.Shape.Instance.Type != KType.Map)
                throw new DerivedTypeException($"{head} has no fields: .fields and .name work on a model or a type with fields.");
            return symbol;
        }

        /// <summary>The fields of the record a path reaches: <c>Order</c>'s, or for <c>Order.address</c> the Address type's.</summary>
        private IDictionary<string, FieldInfo> FieldsAt(string[] path, int count, int offset, MarkupElement self, string whole, out string owner)
        {
            Symbol head = Head(path[0], offset, self);
            owner = head.Name;
            TypeShape shape = head.Shape.Instance;
            for (int i = 1; i < count; i++)
            {
                if (path[i] == "item")
                {
                    if (shape.Type != KType.List) throw new DerivedTypeException($"{whole}: .item is one item of a list field, and {string.Join(".", path.Take(i))} isn't a list.");
                    shape = shape.Element ?? TypeShape.Unknown;
                    continue;
                }
                if (shape.Type != KType.Map) throw new DerivedTypeException($"{whole}: {string.Join(".", path.Take(i))} has no fields.");
                if (!shape.Fields.TryGetValue(path[i], out FieldInfo field)) throw NoField(shape.Name ?? owner, path[i], shape.Fields.Keys);
                shape = field.Shape ?? TypeShape.Unknown;
                if (shape.Type == KType.Type && shape.Instance != null) shape = shape.Instance;
            }
            if (shape.Type != KType.Map) throw new DerivedTypeException($"{whole}: {string.Join(".", path.Take(count))} has no fields.");
            if (count > 1) owner = shape.Name ?? string.Join(".", path.Take(count));
            return shape.Fields;
        }

        private static DerivedTypeException NoField(string type, string name, IEnumerable<string> names)
        {
            string close = Suggestions.Closest(name, names);
            return new DerivedTypeException($"{type} has no field '{name}'." + (close != null ? $" Did you mean {close}?" : $" Its fields are: {string.Join(", ", names)}."));
        }

        private List<string> FieldNames(string path, int offset, MarkupElement self, IReadOnlyDictionary<string, object> options, string display)
        {
            string[] parts = path.Split('.');
            IDictionary<string, FieldInfo> fields = FieldsAt(parts, parts.Length - 1, offset, self, path, out string owner);
            List<FieldInfo> list = fields.Values.ToList();
            if (options == null) return list.Select(f => f.Name).ToList();
            foreach (string key in options.Keys)
            {
                if (key is not ("only" or "except" or "relations"))
                    throw new DerivedTypeException($"{display}: .fields takes only:, except: or relations:, not {key}:.");
            }
            List<string> Names(string key)
            {
                if (!options.TryGetValue(key, out object value)) return null;
                List<string> names = value is List<object> items ? items.Select(Values.ToStr).ToList() : new List<string> { Values.ToStr(value) };
                foreach (string n in names.Where(n => !fields.ContainsKey(n))) throw NoField(owner, n, fields.Keys);
                return names;
            }
            if (Names("only") is List<string> only) list = list.Where(f => only.Contains(f.Name)).ToList();
            if (Names("except") is List<string> except) list = list.Where(f => !except.Contains(f.Name)).ToList();
            if (options.TryGetValue("relations", out object relations))
            {
                string mode = Values.ToStr(relations);
                if (mode is not ("true" or "True" or "false" or "False" or "only"))
                    throw new DerivedTypeException($"{display}: relations: is true, false or only, not {mode}.");
                if (mode is "false" or "False") list = list.Where(f => !IsRelation(f)).ToList();
                else if (mode == "only") list = list.Where(IsRelation).ToList();
            }
            return list.Select(f => f.Name).ToList();
        }

        /// <summary>A relation's records are a model's: <c>author: User</c>, <c>comments: Comment[]</c>.</summary>
        internal static bool IsRelation(FieldInfo field)
        {
            TypeShape shape = field.Shape;
            while (shape is { Type: KType.List }) shape = shape.Element;
            return shape is { Kind: KType.Record };
        }

        /// <summary><c>Post.title</c>: the field's own type. An enum field gives the enum's symbol, under this name.</summary>
        private Symbol FieldType(string path, int offset, MarkupElement self, string display)
        {
            string[] parts = path.Split('.');
            TypeShape shape;
            FieldInfo field = null;
            string owner;
            if (parts[parts.Length - 1] == "item")
            {
                IDictionary<string, FieldInfo> fields = FieldsAt(parts, parts.Length - 2, offset, self, path, out owner);
                string listName = parts[parts.Length - 2];
                if (!fields.TryGetValue(listName, out FieldInfo list)) throw NoField(owner, listName, fields.Keys);
                if (list.Shape?.Type != KType.List)
                    throw new DerivedTypeException($"{path}: .item is one item of a list field, and {string.Join(".", parts.Take(parts.Length - 1))} isn't a list.");
                shape = list.Shape.Element ?? TypeShape.Unknown;
                string declared = list.DeclaredType?.Trim();
                if (declared != null && declared.EndsWith("[]", StringComparison.Ordinal)) field = new FieldInfo(listName, shape, list.Declaration, list.Description, declared.Substring(0, declared.Length - 2));
            }
            else
            {
                IDictionary<string, FieldInfo> fields = FieldsAt(parts, parts.Length - 1, offset, self, path, out owner);
                string last = parts[parts.Length - 1];
                if (!fields.TryGetValue(last, out field)) throw NoField(owner, last, fields.Keys);
                shape = field.Shape ?? TypeShape.Unknown;
            }
            string fieldType = field?.DeclaredType?.Trim().TrimEnd('?');
            if (fieldType != null && TypeInference.WithoutTypeArguments(fieldType) is string bare && !bare.EndsWith("]", StringComparison.Ordinal)
                && result.RootScope.Lookup(bare, int.MaxValue) is Symbol { EnumValues: List<string> values })
                return new Symbol { Name = display, Kind = SymbolKind.Constant, EnumValues = values, Shape = new TypeShape(KType.String), Description = $"The type of {path}: {fieldType}.", DeclarationSpan = field.Declaration ?? default };
            return new Symbol
            {
                Name = display,
                Kind = SymbolKind.Constant,
                Shape = new TypeShape(KType.Type) { Instance = shape },
                Description = fieldType != null ? $"The type of {path}: {fieldType}." : $"The type of {path}.",
                DeclarationSpan = field?.Declaration ?? default,
                FieldTypeText = fieldType,
                RawText = fieldType != null ? rawOf?.Invoke(new List<string> { fieldType }, offset) : null,
            };
        }

        /// <summary>One name in a derived type's text: the type a path starts at, or a field it names.</summary>
        internal readonly record struct Part(int Start, int Length, Symbol Type, FieldInfo Field, string Owner);

        private static readonly System.Text.RegularExpressions.Regex PathPattern =
            new(@"(?<![\w.$'""])([A-Za-z_]\w*)((?:\.[A-Za-z_]\w*)+)(\s*\((?:[^()]|\([^()]*\))*\))?");

        private static readonly System.Text.RegularExpressions.Regex Word = new(@"[A-Za-z_]\w*");

        /// <summary>
        /// The names in <paramref name="text"/> to link: in <c>Post.address.city</c> the type Post and the fields
        /// address and city, and in <c>Post.fields(except: [body])</c> the field body. Offsets are within the text.
        /// </summary>
        internal IEnumerable<Part> Parts(string text, int offset)
        {
            MarkupElement self = EnclosingType(offset);
            foreach (System.Text.RegularExpressions.Match m in PathPattern.Matches(text))
            {
                Symbol head;
                try
                {
                    head = Head(m.Groups[1].Value, offset, self);
                }
                catch (DerivedTypeException)
                {
                    continue;
                }
                if (m.Groups[1].Value != "Self") yield return new Part(m.Groups[1].Index, m.Groups[1].Length, head, null, null);
                TypeShape shape = head.Shape.Instance;
                string owner = head.Name;
                int at = m.Groups[2].Index;
                IDictionary<string, FieldInfo> namesOf = null;
                string namesOwner = null;
                foreach (string segment in m.Groups[2].Value.Split('.').Skip(1))
                {
                    at++;
                    if (segment == "fields" && shape?.Type == KType.Map)
                    {
                        namesOf = shape.Fields;
                        namesOwner = owner;
                        break;
                    }
                    if (segment == "item" && shape?.Type == KType.List)
                    {
                        shape = shape.Element;
                    }
                    else if (shape?.Type == KType.Map && shape.Fields.TryGetValue(segment, out FieldInfo field))
                    {
                        yield return new Part(at, segment.Length, null, field, owner);
                        shape = field.Shape;
                        if (shape?.Type == KType.Type) shape = shape.Instance;
                        owner = shape?.Name ?? owner + "." + segment;
                    }
                    else break;
                    at += segment.Length;
                }
                if (namesOf == null || !m.Groups[3].Success) continue;
                string args = m.Groups[3].Value;
                foreach (System.Text.RegularExpressions.Match w in Word.Matches(args))
                {
                    if (namesOf.TryGetValue(w.Value, out FieldInfo named) && !IsKey(args, w))
                        yield return new Part(m.Groups[3].Index + w.Index, w.Length, null, named, namesOwner);
                }
            }
        }

        private static bool IsKey(string args, System.Text.RegularExpressions.Match word)
        {
            int after = word.Index + word.Length;
            while (after < args.Length && args[after] == ' ') after++;
            return after < args.Length && args[after] == ':';
        }

        /// <summary>The innermost type or model declared around <paramref name="offset"/>, for Self.</summary>
        internal MarkupElement EnclosingType(int offset) =>
            result.DeclaredTypes.Keys.Where(e => e.Span.Contains(offset)).OrderBy(e => e.Span.Length).FirstOrDefault();
    }
}

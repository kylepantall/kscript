using KScript.Metadata;
using System.Globalization;
using System.Text;

using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Runtime
{
    public static partial class Shapes
    {
        #region Declaring

        /// <summary>
        /// Builds the type a &lt;type&gt; element declares: a record type (fields, perhaps joining other record
        /// types with <c>with</c>), or a refinement of one other type (<c>with="int" min="0"</c>).
        /// </summary>
        /// <summary>extends Summry: a name nothing declares gets the check's words; a type with no fn signatures says so.</summary>
        private static string UnknownContract(ElementRun run, string contract, string name)
        {
            if (run.Scope.TryGet(contract, out _)) return $"'{contract}' does not declare method signatures.";
            IEnumerable<string> contracts = run.Scope.Names().Where(n => run.Scope.TryGet(n, out object t) && t is RecordType { Signatures.Count: > 0 });
            string close = KScript.Syntax.Text.Spelling.Closest(contract, contracts);
            return $"Unknown type '{contract}'." + (close != null ? $" Did you mean {close}?" : $" Declare it before {name} or import its file.");
        }

        internal static IKObject Declare(ElementRun run, List<string> bases = null, Func<RecordType, FieldDefinition, bool> inheritField = null, bool allowEmpty = false)
        {
            string name = run.VariableName("name");
            if (Values.IsDeclarable(name))
                throw run.Error($"'{name}' is a built-in type, so a <type> can't use it as its name.", "name", ErrorTypes.Syntax);
            List<string> with = bases ?? TypeNames(run.Raw("with"));
            if (with.Count == 1 && IsRefinable(with[0], run.Scope))
            {
                if (run.Has("extends") || run.ChildElements.Any(e => e.GetAttribute("signature") != null))
                    throw run.Error("Method signatures and extends require a record type.", "extends", ErrorTypes.Type);
                return DeclareRefined(run, name, with[0]);
            }
            // A component's own types, enums, errors and models are declared first, beside it: its fields and
            // methods name them, and the rest of the file can too. Only top-level declarations are exported.
            List<MarkupNode> nested = run.ChildElements.Where(ComponentScript.IsNestedDeclaration).Cast<MarkupNode>().ToList();
            if (nested.Count > 0) run.Interpreter.ExecuteNodes(nested, run.Scope, run.Module);
            foreach (string b in with)
            {
                string baseName = TypeRef.Parse(b).Name;
                if (!Values.IsDeclarable(baseName) && !run.Scope.TryGet(baseName, out _))
                {
                    string close = Spelling.Closest(baseName, Values.DeclarableTypes.Concat(KnownTypes(run.Scope)));
                    throw run.Error(Wording.Of($"Unknown type '{baseName}' in with.") + (close != null ? $" Did you mean {close}?" : string.Empty)
                        + Wording.Of($" Build on a <type> declared before this one, or on a built-in type such as string, int or email."), "with", ErrorTypes.Type);
                }
            }

            string rule = TypeOptions.RefinementOnly.FirstOrDefault(run.Has);
            if (rule != null)
                throw run.Error(TypeOptions.NotOnRecord(rule, name), rule, ErrorTypes.Syntax);

            string extraText = run.Raw("extra")?.Trim().ToLowerInvariant() ?? "drop";
            // The loader has already checked extra is one of drop, keep and error.
            ExtraKeys extra = extraText == "keep" ? ExtraKeys.Keep : extraText == "error" ? ExtraKeys.Error : ExtraKeys.Drop;
            // The type's own scope knows it as Self, so its fields and methods can say Self.fields.
            Scope own = run.Scope.Child();
            var type = new RecordType(name, run.Raw("description"), extra, own, run.Module) { DeclarationOffset = run.Element.NameSpan.Start };
            own.Declare("Self", type);
            Dictionary<string, string> conflicts = JoinBases(type, with, run, inheritField);
            type.Catches = TypeCatch.Collect(run, type.Bases.SelectMany(b => b.Catches), recordFields: true);
            if (run.Has("pattern"))
            {
                if (!RegexValue.TryParse(PatternOf(run.Element), out RegexValue pattern, out string reason))
                    throw run.Error($"pattern on <type name=\"{name}\"> isn't a regular expression: {reason}.", "pattern", ErrorTypes.Syntax);
                type.Pattern = pattern;
            }
            if (run.Element.GetAttribute("parse")?.Value is DecodedText parse) type.Parse = parse;

            string sample = run.Raw("path");
            if (sample != null)
            {
                string path = run.Host.ResolvePath(sample, run.Module.Directory);
                if (!File.Exists(path)) throw run.Error($"The sample file '{sample}' doesn't exist.", "path", ErrorTypes.FileNotFound);
                object data;
                try
                {
                    data = Values.ParseJson(KScript.Runtime.Dependencies.DependencyTrace.ReadText(path));
                }
                catch (KScriptException ex)
                {
                    throw run.Error($"The sample file '{sample}' isn't JSON: {ex.Message}", "path", ErrorTypes.Json);
                }
                SampleTypes.Fill(type, data, sample, run);
            }

            HashSet<string> seen = AddFields(run, type, rulesAndMethods: true);

            // A field two bases disagree on is fine once this type declares it itself.
            string conflict = conflicts.Keys.FirstOrDefault(f => !seen.Contains(f));
            if (conflict != null) throw run.Error(conflicts[conflict], "with", ErrorTypes.Syntax);
            if (run.Raw("extends")?.Trim() == MaskContract.Contract)
            {
                type.IsMask = true;
                if (!type.Fields.Any(d => d.Name == MaskContract.Layout)) throw run.Error(MaskContract.Needs(name), "extends", ErrorTypes.Type);
                // symbols can be left out, when every character is itself, and still be given where the mask is used: Block(symbols: { ... }).
                if (!type.Fields.Any(d => d.Name == MaskContract.Symbols))
                    type.SetField(new FieldDefinition(MaskContract.Symbols, TypeRef.Parse("map?"), null, new object[] { MaskContract.Symbols }, null, null, null, MaskContract.SymbolsHelp, optional: true));
            }
            else if (run.Raw("extends")?.Trim() is string contract)
            {
                IEnumerable<MethodSignature> signatures = contract == ComponentScript.Contract
                    ? MethodSignature.Component
                    : run.Scope.TryGet(contract, out object target) && target is RecordType parent && parent.Signatures.Count > 0
                        ? parent.Signatures.Values
                        : throw run.Error(UnknownContract(run, contract, name), "extends", ErrorTypes.Type);
                type.IsComponent = contract == ComponentScript.Contract;
                foreach (var signature in signatures)
                {
                    // Any render makes a component: one for a window or the terminal stands in for the page's.
                    if (type.IsComponent && signature == MethodSignature.Render && !type.OwnMethods.ContainsKey(signature.Name)
                        && type.OwnMethods.Keys.Any(k => k.StartsWith(ComponentScript.RenderMethod + "(", StringComparison.Ordinal))) continue;
                    if (signature.Problem(type.OwnMethods.GetValueOrDefault(signature.Name)) is string problem)
                        throw run.Error($"{name} must {problem} to extend {contract}.", "extends", ErrorTypes.Type);
                }
            }
            if (!allowEmpty && type.Fields.Count == 0 && type.OwnMethods.Count == 0 && type.Signatures.Count == 0 && !run.Has("extends"))
                throw run.Error(KScript.Syntax.Markup.CodeArguments.TypeNeedsFields(name), null, ErrorTypes.Syntax);
            return type;
        }

        /// <summary>
        /// Adds the fields of a &lt;type&gt; or &lt;error&gt;: its <c>fields</c> attribute, then its &lt;field&gt; elements.
        /// A &lt;type&gt; (<paramref name="rulesAndMethods"/>) can also hold &lt;validate&gt; rules and &lt;fn&gt; methods.
        /// Returns the names it declared, methods as "fn name".
        /// </summary>
        internal static HashSet<string> AddFields(ElementRun run, RecordType type, bool rulesAndMethods = false)
        {
            string name = type.Name;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string fieldsText = run.Raw("fields");
            if (!string.IsNullOrWhiteSpace(fieldsText))
            {
                foreach (string part in Parameter.SplitTopLevel(fieldsText, ','))
                {
                    if (part.Trim().Length == 0) continue;
                    FieldDefinition field = ParseInlineField(part.Trim(), run);
                    if (!seen.Add(field.Name)) throw run.Error($"<{run.Name} name=\"{name}\"> lists the field '{field.Name}' twice.", "fields", ErrorTypes.Syntax);
                    SetOwnField(type, field, run);
                }
            }

            var own = new TypeRules();
            foreach (MarkupElement e in run.ChildElements)
            {
                if (rulesAndMethods && (e.Name == "catch" || ComponentScript.IsNestedDeclaration(e) || own.TryAddChild(e, run, allowNormalize: false))) continue;
                if (ComponentScript.NestedDeclarations.Contains(e.Name)) throw run.Error(ComponentScript.NestedOnlyInComponent(e), null, ErrorTypes.Syntax);
                if (rulesAndMethods && e.Name == CodeParser.ConstructWord)
                {
                    if (type.Constructors.Any(c => c.Owner == type)) throw run.Error($"{name} has two construct blocks. Keep one.", null, ErrorTypes.Syntax);
                    foreach (MarkupElement input in e.ChildElements.Where(c => c.Name == "field"))
                    {
                        FieldDefinition listed = ParseFieldElement(input, run);
                        if (listed.Computed) throw run.Error($"construct lists what a caller may pass, so '{listed.Name}' can't be worked out with =>. Declare it below construct.", null, ErrorTypes.Syntax);
                        if (!seen.Add(listed.Name)) throw run.Error($"<{run.Name} name=\"{name}\"> lists the field '{listed.Name}' twice.", null, ErrorTypes.Syntax);
                        listed.Input = true;
                        SetOwnField(type, listed, run);
                    }
                    type.Constructors.Add((type, e));
                    continue;
                }
                if (rulesAndMethods && e.Name == "fn")
                {
                    string method = e.GetAttributeValue("name")?.Trim().TrimStart('@');
                    if (string.IsNullOrEmpty(method)) throw run.Error($"A method needs a name: <fn name=\"area\" value=\"$width * $height\" />.", null, ErrorTypes.Syntax);
                    if (type.Field(method) != null && !type.Bases.Any(b => b.Field(method) != null)) throw run.Error($"{name} has a field and a method both called '{method}'.", null, ErrorTypes.Syntax);
                    if (ComponentScript.IsRender(e))
                    {
                        // A component has one render for each place it is drawn; its content shows which.
                        string surface = ComponentScript.SurfaceOf(e, element => run.Module.Elements.TryGetValue(element, out ElementDefinition d) ? d.Package?.Name : null)
                            ?? throw run.Error(ComponentScript.NameTheSurface(name), null, ErrorTypes.Syntax);
                        if (!seen.Add("fn " + ComponentScript.RenderKey(surface)))
                            throw run.Error(ComponentScript.TwoRenders(name, surface), null, ErrorTypes.Syntax);
                        type.OwnMethods[ComponentScript.RenderKey(surface)] = e;
                        continue;
                    }
                    if (!seen.Add("fn " + method))
                        throw run.Error($"{name} declares the method '{method}' twice.", null, ErrorTypes.Syntax);
                    if (e.GetAttribute("signature") != null)
                        type.Signatures.Add(method, MethodSignature.From(e));
                    else
                    {
                        if (e.GetAttribute("optional") != null)
                            throw run.Error($"Only a method signature can be optional ({method}).", null, ErrorTypes.Syntax);
                        type.OwnMethods[method] = e;
                    }
                    continue;
                }
                if (e.Name != "field")
                {
                    throw run.Error(rulesAndMethods ? Wording.Of($"<type> can only hold <field>, <construct>, <validate>, <normalize>, <value> and <fn> elements, not <{e.Name}>.") : Wording.Of($"<{run.Name}> can only hold <field> elements, not <{e.Name}>."), null, ErrorTypes.Syntax);
                }
                FieldDefinition field = ParseFieldElement(e, run);
                if (!seen.Add(field.Name))
                {
                    // The second one is the mistake: point at it, as the check does.
                    throw new KScriptException($"<{run.Name} name=\"{name}\"> lists the field '{field.Name}' twice.", ErrorTypes.Syntax) { Offset = e.Span.Start, OffsetModule = run.Module };
                }
                SetOwnField(type, field, run);
            }
            type.Validators.AddRange(own.Validators);
            return seen;
        }

        /// <summary>The pattern attribute's text: a regex literal (/.../i) or a plain pattern.</summary>
        private static string PatternOf(MarkupElement e) => e.GetAttributeValue("pattern");

        /// <summary><c>User, Auditable</c> or <c>[User, Auditable]</c>.</summary>
        internal static List<string> TypeNames(string text)
        {
            string t = (text ?? string.Empty).Trim();
            if (t.StartsWith('[') && t.EndsWith(']')) t = t.Substring(1, t.Length - 2);
            return Parameter.SplitTopLevel(t, ',').Select(n => n.Trim().Trim('\'', '"')).Where(n => n.Length > 0).ToList();
        }

        /// <summary>A built-in type, a list type, an &lt;enum&gt; or another refinement: a type that can have rules, rather than fields.</summary>
        private static bool IsRefinable(string name, Scope scope)
        {
            TypeRef t = TypeRef.Parse(name);
            if (t == null) return false;
            if (t.Args != null) t = t.ArgBase;
            if (t.IsBuiltIn || t.ListDepth > 0) return true;
            return scope.TryGet(t.Name, out object found) && (found is RefinedType || found is EnumType);
        }

        private static RefinedType DeclareRefined(ElementRun run, string name, string baseName)
        {
            TypeRef baseType = TypeRef.Parse(baseName);
            if (baseType.Optional) throw run.Error($"with=\"{baseName}\": a type's base can't allow null. Write {name}? where the type is used instead.", "with", ErrorTypes.Syntax);
            if (TypeOptions.RecordOnly.FirstOrDefault(run.Has) is string recordOption)
                throw run.Error(TypeOptions.NotOnRefinement(recordOption, name, baseName), recordOption, ErrorTypes.Syntax);
            if (!baseType.IsBuiltIn && baseType.Args == null && baseType.ListDepth == 0 && run.Scope.TryGet(baseType.Name, out object found) && found is RefinedType inner) baseType = TypeRef.Of(inner);
            TypeRules rules = TypeRules.Read(run.Element, run);
            Dictionary<string, MarkupElement> methods = null;
            foreach (MarkupElement e in run.ChildElements)
            {
                if (e.Name == "catch") continue;
                if (e.Name == "fn")
                {
                    string method = e.GetAttributeValue("name")?.Trim().TrimStart('@');
                    if (string.IsNullOrEmpty(method)) throw run.Error("A method needs a name.", null, ErrorTypes.Syntax);
                    methods ??= new Dictionary<string, MarkupElement>(StringComparer.Ordinal);
                    methods[method] = e;
                    continue;
                }
                if (!rules.TryAddChild(e, run, allowNormalize: true))
                    throw run.Error($"<type name=\"{name}\"> is made from {baseName}, so it can only hold <validate>, <normalize> and <value> rules or <fn> methods, not <{e.Name}>.", null, ErrorTypes.Syntax);
            }
            IReadOnlyList<string> variants = Array.Empty<string>();
            if (run.Raw(TypeVariants.Rule) is string variantText)
            {
                if (TypeVariants.Problem(name, variantText) is string problem) throw run.Error(problem, TypeVariants.Rule, ErrorTypes.Syntax);
                variants = TypeVariants.Read(variantText);
            }
            var type = new RefinedType(name, baseType, rules, run.Raw("description"), run.Scope, run.Module, methods)
            {
                DeclarationOffset = run.Element.NameSpan.Start,
                VariantNames = variants,
            };
            type.Catches = TypeCatch.Collect(run, type.BaseRefinement?.Catches ?? Array.Empty<TypeCatch>(), recordFields: false);
            // The same check the editor makes: each rule against the type's base, such as one_of values an int can't be.
            if (TypeRules.DeclarationProblems(run.Raw, type.Root(), name).FirstOrDefault() is { Message: not null } ruleProblem)
                throw run.Error(ruleProblem.Message, run.Has(ruleProblem.Rule) ? ruleProblem.Rule : null, ErrorTypes.Syntax);
            return type;
        }

        /// <summary>
        /// Copies the fields and rules of the types named in <c>with</c>, in order. Returns the fields two bases
        /// give different types, with the message to fail with unless the new type declares them itself.
        /// </summary>
        private static Dictionary<string, string> JoinBases(RecordType type, List<string> with, ElementRun run, Func<RecordType, FieldDefinition, bool> inheritField)
        {
            var conflicts = new Dictionary<string, string>(StringComparer.Ordinal);
            var origin = new Dictionary<string, RecordType>(StringComparer.Ordinal);
            var methodOrigin = new Dictionary<string, RecordType>(StringComparer.Ordinal);
            RecordType patternOrigin = null;
            foreach (string baseName in with)
            {
                if (!run.Scope.TryGet(baseName, out object found) || found is not RecordType b)
                {
                    string why = found is RefinedType || IsRefinable(baseName, run.Scope)
                        ? $"{baseName} isn't a type with fields, and a type made from one ({baseName}) can't join others. Use with=\"{baseName}\" on its own for rules on a {baseName}."
                        : $"{baseName} isn't a type declared before this one.";
                    throw run.Error($"<type name=\"{type.Name}\" with=\"...\">: {why}", "with", ErrorTypes.Type);
                }
                if (b.IsA(type) || type.Bases.Contains(b)) throw run.Error($"<type name=\"{type.Name}\"> joins {b.Name} twice.", "with", ErrorTypes.Syntax);
                type.AddBase(b);
                foreach (var constructor in b.Constructors)
                    if (!type.Constructors.Contains(constructor)) type.Constructors.Add(constructor);
                foreach (Validator validator in b.Validators)
                    if (!type.Validators.Contains(validator)) type.Validators.Add(validator);
                foreach (KeyValuePair<string, MarkupElement> m in b.OwnMethods)
                {
                    if (type.OwnMethods.TryAdd(m.Key, m.Value)) methodOrigin[m.Key] = b;
                    else if (type.OwnMethods[m.Key] != m.Value)
                        conflicts["fn " + m.Key] = $"{type.Name} gets the method '{m.Key}' from {methodOrigin[m.Key].Name} and {b.Name}. Declare fn {m.Key} in {type.Name} to choose.";
                }
                if (b.Pattern != null && type.Pattern != null && type.Pattern != b.Pattern)
                    throw run.Error($"{type.Name} joins two types read from text ({patternOrigin.Name} and {b.Name}), so it can't tell which pattern to use.", "with", ErrorTypes.Syntax);
                if (b.Pattern != null && type.Pattern == null) patternOrigin = b;
                type.Pattern ??= b.Pattern;
                type.Parse ??= b.Parse;
                foreach (FieldDefinition f in b.Fields)
                {
                    if (inheritField != null && !inheritField(b, f)) continue;
                    FieldDefinition existing = type.Field(f.Name);
                    if (existing == null)
                    {
                        type.SetField(f);
                        origin[f.Name] = b;
                    }
                    else if (BaseName(existing.Type) != BaseName(f.Type) || existing.Type.ListDepth != f.Type.ListDepth)
                    {
                        conflicts[f.Name] = $"{type.Name} gets '{f.Name}' from {origin[f.Name].Name} ({existing.Type}) and {b.Name} ({f.Type}). Declare {f.Name} in {type.Name} to choose.";
                    }
                    else if (f.Type.Inline is RefinedType || f.Type.Args != null && f.Type.ListDepth == 0)
                    {
                        RefinedType rules = f.Type.Inline as RefinedType ?? f.Type.Refined(b.Closure, b.Module);
                        // Both bases have the field: the second one's rules apply on top of the first's.
                        var both = new RefinedType(rules.Name, existing.Type.WithOptional(false), rules.Rules, null, rules.Closure, rules.Module);
                        type.SetField(existing.WithType(TypeRef.Of(both, 0, existing.Type.Optional && f.Type.Optional), existing.Optional && f.Optional));
                    }
                }
            }
            return conflicts;
        }

        /// <summary>The name of the type under any field rules: string for <c>string(min: 1)</c>.</summary>
        private static string BaseName(TypeRef t)
        {
            if (t.Args != null) t = t.ArgBase.WithOptional(t.Optional);
            while (t.Inline is RefinedType r && r.Name == r.Base.WithOptional(false).ToString()) t = r.Base;
            return t.WithOptional(false).ToString();
        }

        /// <summary>
        /// Adds a field the type declares itself. One that replaces a base's field must keep that field's type or
        /// narrow it (a refinement of it, or a type that joins it), so the record still fits where the base does.
        /// </summary>
        private static void SetOwnField(RecordType type, FieldDefinition field, ElementRun run)
        {
            FieldDefinition inherited = type.Field(field.Name);
            if (inherited != null && type.Bases.Count > 0 && !Narrows(field.Type, inherited.Type, run.Scope))
                throw run.Error($"{type.Name} declares '{field.Name}' as {field.Type}, but it joins a type where it is {inherited.Type}. Use {inherited.Type}, or a type made from it.", null, ErrorTypes.Type);
            type.SetField(field);
        }

        private static bool Narrows(TypeRef own, TypeRef inherited, Scope scope)
        {
            string target = BaseName(inherited);
            if (own.ListDepth != inherited.ListDepth) return false;
            // Each step goes down to a base declared before, so this ends.
            while (true)
            {
                if (BaseName(own) == target || own.WithOptional(false).ToString() == target) return true;
                object resolved = own.Inline ?? (own.IsBuiltIn ? null : scope.TryGet(own.Name, out object f) ? f : null);
                switch (resolved)
                {
                    case RefinedType r:
                        own = r.Base;
                        continue;
                    case RecordType record:
                        // A type declared later can't be checked yet; a known one must join the inherited type.
                        return !(scope.TryGet(target, out object t) && t is RecordType wanted) || record.IsA(wanted);
                    case null when !own.IsBuiltIn:
                        return true;
                    default:
                        return false;
                }
            }
        }

        /// <summary><c>login: string</c>, <c>avatar_url?: string</c>, <c>tags: string[] = []</c> or just <c>name</c>.</summary>
        private static FieldDefinition ParseInlineField(string text, ElementRun run)
        {
            ExprNode defaultValue = null;
            // Only a name and a type come before the first '=', so it starts the default.
            int eq = text.IndexOf('=');
            if (eq >= 0)
            {
                ParseResult parsed = ExpressionParser.ParseExpression(text.Substring(eq + 1));
                if (!parsed.Success)
                    throw run.Error($"The default of '{text.Substring(0, eq).Trim()}' isn't a valid expression: {parsed.Errors[0].Words}", "fields", ErrorTypes.Syntax);
                defaultValue = parsed.Root;
                text = text.Substring(0, eq).Trim();
            }
            string typeText = null;
            int colon = text.IndexOf(':');
            if (colon >= 0)
            {
                typeText = text.Substring(colon + 1).Trim();
                text = text.Substring(0, colon).Trim();
            }
            if (run.Module.IsCode && KScript.Syntax.Markup.OldSpellings.OptionalIsOnName(text, typeText, codeFile: true) is string onName)
                throw run.Error(onName, "fields", ErrorTypes.Syntax);
            bool optional = text.EndsWith('?');
            string name = optional ? text.Substring(0, text.Length - 1).TrimEnd() : text;
            CheckFieldName(name, run, "fields");
            TypeRef type = ParseFieldType(typeText, name, run, "fields");
            return new FieldDefinition(name, type, null, new object[] { name }, defaultValue, null, null, null, optional);
        }

        private static FieldDefinition ParseFieldElement(MarkupElement e, ElementRun run)
        {
            // The loader has already checked the name is there.
            string name = e.GetAttributeValue("name").Trim();
            if (run.Module.IsCode && KScript.Syntax.Markup.OldSpellings.OptionalIsOnName(name, e.GetAttributeValue("type")?.Trim(), codeFile: true) is string onName)
                throw run.Error(onName, null, ErrorTypes.Syntax);
            bool optional = name.EndsWith('?');
            if (optional) name = name.Substring(0, name.Length - 1).TrimEnd();
            CheckFieldName(name, run, null);
            TypeRef type = ParseFieldType(e.GetAttributeValue("type"), name, run, null);
            string from = e.GetAttributeValue("from")?.Trim();
            List<object> path = from != null ? FieldDefinition.ParsePath(from) : new List<object> { name };
            if (path == null) throw run.Error($"from=\"{from}\" on the field '{name}' isn't a path. Write keys joined by dots, with [0] for a list item: owner.login, items[0].name.", null, ErrorTypes.Syntax);
            // The loader has already checked optional is yes or no.
            bool optionalAttribute = Values.ParseBool(e.GetAttributeValue("optional")) == true;
            DecodedText value = e.GetAttribute("value")?.Value;
            DecodedText defaultText = e.GetAttribute("default")?.Value;
            if (value != null && (from != null || defaultText != null))
                throw run.Error($"The field '{name}' has a value, so it is worked out rather than read: it can't also have from or default.", null, ErrorTypes.Syntax);
            TypeRules rules = TypeRules.Read(e, run);
            if (!rules.IsEmpty)
            {
                // title: string(min: 1) is a string with rules of its own: a refinement with no name.
                var refined = new RefinedType(type.WithOptional(false).ToString(), type.WithOptional(false), rules, null, run.Scope, run.Module);
                if (rules.ProblemFor(refined.Root(), $"the field '{name}'") is string problem) throw run.Error(problem, null, ErrorTypes.Syntax);
                type = TypeRef.Of(refined, 0, type.Optional);
            }
            return new FieldDefinition(name, type, from, path, null, defaultText, value, e.GetAttributeValue("description"), optional || optionalAttribute)
            {
                Private = TypeBody.IsPrivate(e),
            };
        }

        private static void CheckFieldName(string name, ElementRun run, string attribute)
        {
            if (name.Length == 0) throw run.Error("A field needs a name, such as login or avatar_url?.", attribute, ErrorTypes.Syntax);
            if (!Lexer.IsIdentStart(name[0]) || !name.All(Lexer.IsIdentChar))
                throw run.Error($"'{name}' can't be a field name: use letters, digits and _, starting with a letter. To read a key like '{name}', use <field name=\"...\" from=\"{name}\" />.", attribute, ErrorTypes.Syntax);
        }

        private static TypeRef ParseFieldType(string text, string field, ElementRun run, string attribute)
        {
            if (string.IsNullOrWhiteSpace(text)) return TypeRef.Any();
            return TypeRef.Parse(text) ?? throw run.Error($"'{text}' isn't a type for the field '{field}'. Write a name such as string, int or User, with [] for a list and ? to allow null.", attribute, ErrorTypes.Syntax);
        }

        #endregion
    }
}

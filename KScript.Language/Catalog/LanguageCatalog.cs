using KScript.Runtime;

using A = KScript.Metadata.AttributeInfo;
using K = KScript.Metadata.AttributeKind;

namespace KScript.Language.Catalog
{
    /// <summary>
    /// Everything the tooling knows about KScript 2: elements and their attributes, commands, methods, retired v1
    /// syntax, built-in variables, and the package each one belongs to.
    ///
    /// The interpreter is the source of truth: every package registers its elements, commands, methods and variables
    /// with their descriptions (<see cref="KScriptPackage"/>), and the retired v1 syntax is in <see cref="Retired"/>.
    /// This class reads all of that. The only things described here directly are the parts of the KScript 2 proposal
    /// that no package implements yet (<c>Planned</c>); once a package implements one, the package wins.
    /// </summary>
    public sealed class LanguageCatalog
    {
        private static readonly Lazy<LanguageCatalog> DefaultInstance = new Lazy<LanguageCatalog>(() => new LanguageCatalog());

        private readonly Dictionary<string, ElementInfo> elements = new Dictionary<string, ElementInfo>(StringComparer.OrdinalIgnoreCase);

        // Names as written, so KScript.Http's <Delete> and a script's own <delete> are both known: an exact match wins.
        private readonly Dictionary<string, ElementInfo> exactElements = new Dictionary<string, ElementInfo>(StringComparer.Ordinal);
        private readonly Dictionary<string, RetiredInfo> retiredElements = new Dictionary<string, RetiredInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RetiredInfo> retiredAttributes = new Dictionary<string, RetiredInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CallableInfo> commands = new Dictionary<string, CallableInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RetiredInfo> retiredCommands = new Dictionary<string, RetiredInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly List<CallableInfo> methods = new List<CallableInfo>();
        private readonly Dictionary<string, IReadOnlyList<ValueFieldInfo>> variableFields = new Dictionary<string, IReadOnlyList<ValueFieldInfo>>(StringComparer.Ordinal);
        private readonly Dictionary<string, (string Type, string Description)> builtInVariables = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> variablePackages = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, ValueFieldInfo>> typeFields = new Dictionary<string, Dictionary<string, ValueFieldInfo>>();
        private readonly Dictionary<string, string> packages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<string>> packageRequires = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly List<PackageSource> packageSources = new List<PackageSource>();

        /// <summary>The scripts a package ships, whose declarations every script that imports it sees.</summary>
        /// <summary>Every KScript script the packages ship (such as KScript.Auth's Ownable mixin).</summary>
        public IReadOnlyList<PackageSource> PackageSources => packageSources;

        public IEnumerable<PackageSource> SourcesOf(string package) => packageSources.Where(s => string.Equals(s.Package, package, StringComparison.OrdinalIgnoreCase));

        /// <summary>The package script at a path, or null.</summary>
        public PackageSource SourceAt(string path) =>
            PackageSource.IsSource(path) ? packageSources.FirstOrDefault(s => string.Equals(s.Path, path, StringComparison.Ordinal)) : null;

        public static LanguageCatalog Default => DefaultInstance.Value;

        public LanguageCatalog() : this(PackageRegistry.Default)
        {
        }

        public LanguageCatalog(PackageRegistry registry)
        {
            foreach (string name in registry.Names)
            {
                packages[name] = registry.DescriptionOf(name);
            }

            // Core first, so a name another package reuses keeps its core meaning.
            foreach (KScriptPackage package in registry.LoadAll().OrderBy(p => p.Name == "KScript.Core" ? 0 : 1).ThenBy(p => p.Name, StringComparer.Ordinal))
            {
                AddPackage(package);
            }

            AddRetired();
            AddPlanned();
            AddVariables();
        }

        #region Lookups

        public IEnumerable<ElementInfo> Elements => exactElements.Values;
        public IEnumerable<CallableInfo> Commands => commands.Values;
        public IEnumerable<CallableInfo> Methods => methods;
        public IEnumerable<string> RetiredElementNames => retiredElements.Keys;

        /// <summary>Every package a script can import, with its description (installed or not).</summary>
        public IReadOnlyDictionary<string, string> Packages => packages;

        public ElementInfo GetElement(string name) =>
            name == null ? null : exactElements.TryGetValue(name, out ElementInfo exact) ? exact : elements.TryGetValue(name, out ElementInfo e) ? e : null;

        /// <summary>True when an element's attribute holds a list of names, such as &lt;Middleware use&gt; or &lt;Resource only&gt;.</summary>
        /// <c>KScript.Document</c> is <c>Document</c> from the package that has it, as in a script.
        public bool IsNameList(string element, string attribute)
        {
            ElementInfo info = GetElement(element);
            if (info == null && element != null && element.StartsWith("KScript.", StringComparison.Ordinal)) info = GetElement(element.Substring(8));
            return info?.GetAttribute(attribute)?.IsNameList == true;
        }

        public RetiredInfo GetRetiredElement(string name) => name != null && retiredElements.TryGetValue(name, out RetiredInfo r) ? r : null;

        public RetiredInfo GetRetiredAttribute(string name) => name != null && retiredAttributes.TryGetValue(name, out RetiredInfo r) ? r : null;

        /// <summary>An attribute the element no longer has: one that was renamed on it (to: is now into:), else a retired v1 attribute.</summary>
        public RetiredInfo GetRetiredAttribute(ElementInfo element, string name) => Retired.RenamedAttribute(element, name) ?? GetRetiredAttribute(name);

        public CallableInfo GetCommand(string name) => name != null && commands.TryGetValue(name, out CallableInfo c) ? c : null;

        public RetiredInfo GetRetiredCommand(string name) => name != null && retiredCommands.TryGetValue(name, out RetiredInfo r) ? r : null;

        /// <summary>Methods with this name, best match for the receiver type first.</summary>
        public IEnumerable<CallableInfo> GetMethods(string name, string receiverType = KType.Any, ReceiverFacts facts = null) =>
            methods.Where(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase))
                   .OrderBy(m => MethodRank(m, receiverType, facts));

        /// <summary>Every type some method is for, such as date, list or response.</summary>
        public IEnumerable<string> MethodReceivers => methods.Select(m => m.ReceiverType).Distinct(StringComparer.Ordinal);

        /// <summary>Applicable methods, once per name. A native list (such as semver[]) also has every list method.</summary>
        public IEnumerable<CallableInfo> MethodsFor(string receiverType, ReceiverFacts facts = null) =>
            methods.Select(m => (Method: m, Rank: MethodRank(m, receiverType, facts)))
                   .Where(match => match.Rank < NoMatch)
                   .GroupBy(match => match.Method.Name, StringComparer.OrdinalIgnoreCase)
                   .Select(group => group.MinBy(match => match.Rank).Method);

        private const int NoMatch = int.MaxValue;

        /// <summary>
        /// Where the method's receiver comes in the order the runtime looks methods up for a value of this type
        /// (<see cref="KScript.Metadata.MethodReceivers.CandidatesFor"/>), or <see cref="NoMatch"/>. A value of no known type
        /// may have any method: its exact receiver's first, then any value's, then the rest.
        /// </summary>
        private static int MethodRank(CallableInfo method, string receiverType, ReceiverFacts facts)
        {
            if (receiverType == null || receiverType == KType.Any)
                return method.ReceiverType == KType.Any ? 0 : 1;
            int rank = 0;
            foreach (string receiver in KScript.Metadata.MethodReceivers.CandidatesFor(receiverType, method.Name, facts))
            {
                if (receiver == method.ReceiverType) return rank;
                rank++;
            }
            return NoMatch;
        }

        /// <summary>Variables that exist without being declared, such as <c>$args</c> or <c>$request</c> in pages.</summary>
        public IReadOnlyDictionary<string, (string Type, string Description)> BuiltInVariables => builtInVariables;

        /// <summary>The package that provides a built-in variable (null for ones every script and page has).</summary>
        /// <summary>The keys a built-in map variable always has (<c>$os.name</c>), or none.</summary>
        public IReadOnlyList<ValueFieldInfo> FieldsOfVariable(string name) =>
            name != null && variableFields.TryGetValue(name, out IReadOnlyList<ValueFieldInfo> fields) ? fields : Array.Empty<ValueFieldInfo>();

        public string PackageOfVariable(string name) => name != null && variablePackages.TryGetValue(name, out string p) ? p : null;

        /// <summary>The package's name as written in &lt;import&gt;, or null if there is no such package.</summary>
        public string FindPackage(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string full = PackageRegistry.Normalise(name);
            return packages.Keys.FirstOrDefault(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The package and the packages it brings with it (KScript.Terminal brings KScript.Markdown).</summary>
        public IEnumerable<string> WithRequired(string package)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<string>();
            stack.Push(package);
            while (stack.Count > 0)
            {
                string p = stack.Pop();
                if (p == null || !seen.Add(p)) continue;
                yield return p;
                if (packageRequires.TryGetValue(p, out List<string> required))
                {
                    foreach (string r in required) stack.Push(r);
                }
            }
        }

        /// <summary>The fields of a type of value, read with a dot: <c>$request.query</c>, <c>$response.status</c>, <c>$date.year</c>.</summary>
        public IReadOnlyDictionary<string, ValueFieldInfo> FieldsOf(string type) =>
            type != null && typeFields.TryGetValue(type, out Dictionary<string, ValueFieldInfo> f) ? f : NoFields;

        /// <summary>The field called <paramref name="name"/> on values of <paramref name="type"/>, or null.</summary>
        public ValueFieldInfo GetField(string type, string name) =>
            type != null && name != null && typeFields.TryGetValue(type, out Dictionary<string, ValueFieldInfo> f) && f.TryGetValue(name, out ValueFieldInfo field) ? field : null;

        /// <summary>Every field of every type of value.</summary>
        public IEnumerable<ValueFieldInfo> Fields => typeFields.Values.SelectMany(f => f.Values);

        /// <summary>Every type that has methods or fields, such as date, list or response.</summary>
        public IEnumerable<string> MemberTypes =>
            methods.Where(m => !m.Planned).Select(m => m.ReceiverType).Concat(typeFields.Keys).Distinct(StringComparer.Ordinal);

        /// <summary>A method that was renamed, with what to write instead, or null.</summary>
        public RetiredInfo GetRetiredMethod(string type, string name) => RetiredMembers.Method(type, name);

        /// <summary>A method of this name that was renamed on some type, for a value whose type is not known, or null.</summary>
        public RetiredInfo GetRetiredMethod(string name) =>
            // ->where() left lists but is still a query's: an unknown value may be one, so only names nothing has any more.
            methods.Any(m => !m.Planned && m.Name == name) ? null : RetiredMembers.Named(name).FirstOrDefault();

        private static readonly IReadOnlyDictionary<string, ValueFieldInfo> NoFields = new Dictionary<string, ValueFieldInfo>();

        private void AddField(ValueFieldInfo field)
        {
            if (!typeFields.TryGetValue(field.Receiver, out Dictionary<string, ValueFieldInfo> fields))
            {
                typeFields[field.Receiver] = fields = new Dictionary<string, ValueFieldInfo>(StringComparer.Ordinal);
            }
            fields.TryAdd(field.Name, field);
        }

        #endregion

        #region Packages

        private void AddPackage(KScriptPackage package)
        {
            packages[package.Name] = package.Description;
            packageRequires[package.Name] = package.Requires.Select(PackageRegistry.Normalise).ToList();
            packageSources.AddRange(package.Sources);

            foreach (ElementDefinition e in package.Elements.Values)
            {
                AddElement(e.Info);
            }
            foreach (CommandDefinition c in package.Commands.Values)
            {
                commands.TryAdd(c.Name, c.Info);
            }
            foreach (MethodDefinition m in package.Methods)
            {
                if (!methods.Any(x => x.Name == m.Name && x.ReceiverType == m.Info.ReceiverType)) methods.Add(m.Info);
            }
            foreach (ValueFieldDefinition f in package.Fields)
            {
                AddField(f.Info);
            }
            foreach (VariableDefinition v in package.Variables.Values)
            {
                if (builtInVariables.ContainsKey(v.Name)) continue;
                builtInVariables[v.Name] = (v.Type, v.Description);
                if (v.Fields.Count > 0) variableFields[v.Name] = v.Fields;
                if (package.Name != "KScript.Core") variablePackages[v.Name] = package.Name;
            }
        }

        #endregion

        #region Retired v1 syntax

        private void AddRetired()
        {
            foreach (var kv in Retired.Elements)
            {
                if (!elements.ContainsKey(kv.Key)) retiredElements[kv.Key] = kv.Value;
            }
            foreach (var kv in Retired.RenamedElements)
            {
                if (!elements.ContainsKey(kv.Key)) retiredElements[kv.Key] = kv.Value;
            }
            foreach (var kv in Retired.Attributes) retiredAttributes[kv.Key] = kv.Value;
            foreach (var kv in Retired.Commands)
            {
                if (!commands.ContainsKey(kv.Key)) retiredCommands[kv.Key] = kv.Value;
            }
        }

        #endregion

        #region Planned

        private void AddPlanned()
        {
            AddPlannedElement(new ElementInfo("render", "Replaces the content of a page element. Non-KScript elements inside are output as HTML, with `{ }` values escaped.", ContentKind.Markup,
                new A("target", K.Selector, "The element to fill, as a CSS selector.", true),
                new A("raw", K.Bool, "true outputs values without HTML escaping.")));
            AddPlannedElement(new ElementInfo("on", "Runs its body when a DOM event fires (browser). `$event` holds the event.", ContentKind.Statements,
                new A("event", K.Text, "The event name, such as click or input.", true),
                new A("target", K.Selector, "The element to listen on.", true)));

            AddPlannedCommand("dom", "selector", "A page element (browser): ->value(), ->text(), ->add_class()...", KType.Element);

            AddPlannedMethod(KType.Element, "value", "", "The value of an input.", KType.String);
            AddPlannedMethod(KType.Element, "text", "", "The text content.", KType.String);
            AddPlannedMethod(KType.Element, "attr", "name, value?", "Reads or sets an attribute.", KType.String);
            AddPlannedMethod(KType.Element, "add_class", "name", "Adds a CSS class.", KType.Element);
            AddPlannedMethod(KType.Element, "remove_class", "name", "Removes a CSS class.", KType.Element);
            AddPlannedMethod(KType.Element, "show", "", "Shows the element.", KType.Element);
            AddPlannedMethod(KType.Element, "hide", "", "Hides the element.", KType.Element);
        }

        private void AddPlannedElement(ElementInfo e) => AddElement(e);

        private void AddElement(ElementInfo e)
        {
            elements.TryAdd(e.Name, e);
            exactElements.TryAdd(e.Name, e);
        }

        private void AddPlannedCommand(string name, string parameters, string description, string returns)
        {
            if (commands.ContainsKey(name)) return;
            commands[name] = new CallableInfo(CallableKind.Command, name, description, new[] { Signature.Parse(parameters) }) { ReturnType = returns };
            retiredCommands.Remove(name);
        }

        private void AddPlannedMethod(string receiver, string name, string parameters, string description, string returns)
        {
            if (methods.Any(m => m.Name == name && m.ReceiverType == receiver)) return;
            methods.Add(new CallableInfo(CallableKind.Method, name, description, new[] { Signature.Parse(parameters) }) { ReceiverType = receiver, ReturnType = returns });
        }

        #endregion

        #region Variables

        private void AddVariables()
        {
            builtInVariables.TryAdd("event", (KType.Map, "The event a handler runs for, in on-* attributes and `<on>` blocks: `$event.value`, `$event.key`, `$event.data`... Its fields depend on the handler."));

            foreach ((string name, string type, string description) in new[]
            {
                ("type", KType.String, "The error type, such as FileNotFound."),
                ("message", KType.String, "What went wrong."),
                ("file", KType.String, "The script the error came from."),
                ("line", KType.Number, "The line the error came from."),
                ("column", KType.Number, "The column the error came from."),
                ("status", KType.Number, "The HTTP status its error type carries, such as 404, or null."),
                ("cause", KType.Error, "The error that led to this one, or null."),
            })
            {
                AddField(new ValueFieldInfo(KType.Error, name, type, description));
            }
        }

        #endregion
    }
}

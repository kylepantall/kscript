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
        #region JSON Schema

        /// <summary>The type as a JSON Schema (draft 2020-12) map. Other named types go in $defs.</summary>
        public static Dictionary<string, object> Schema(RecordType root)
        {
            var defs = new Dictionary<string, object>(StringComparer.Ordinal);
            var schema = new Dictionary<string, object> { ["$schema"] = "https://json-schema.org/draft/2020-12/schema" };
            foreach (var kv in ObjectSchema(root, root, defs, "#/$defs/")) schema[kv.Key] = kv.Value;
            if (defs.Count > 0) schema["$defs"] = defs;
            return schema;
        }

        /// <summary>
        /// A type as written where a type goes (<c>Person</c>, <c>Person[]</c>, <c>int</c>), as JSON Schema for an
        /// OpenAPI document: named &lt;type&gt;s and &lt;enum&gt;s go in <paramref name="defs"/> and are referred to as
        /// <c>{refBase}Name</c> (<c>#/components/schemas/Person</c>). Null when the type isn't one KScript knows.
        /// </summary>
        public static Dictionary<string, object> SchemaFor(string type, Scope scope, Module module, Dictionary<string, object> defs, string refBase)
        {
            TypeRef t = TypeRef.Parse(type);
            if (t == null) return null;
            return SchemaOf(t, scope, module, null, defs, refBase, named: true);
        }

        /// <summary>A parameter's type, as written in <paramref name="fn"/>, as JSON Schema: its types are the ones the function can see.</summary>
        public static Dictionary<string, object> SchemaFor(string type, UserFunction fn, Dictionary<string, object> defs, string refBase) =>
            SchemaFor(type, fn.Closure, fn.Module, defs, refBase);

        /// <summary>The named type (a &lt;type&gt; or &lt;enum&gt;) a type refers to, or null: <c>Person</c> for <c>Person[]?</c>.</summary>
        public static object ResolveNamed(string type, Scope scope, Module module)
        {
            TypeRef t = TypeRef.Parse(type);
            if (t == null || t.IsBuiltIn) return null;
            try
            {
                return Resolve(t, scope, module);
            }
            catch (KScriptException)
            {
                return null;
            }
        }

        private static Dictionary<string, object> ObjectSchema(RecordType type, RecordType root, Dictionary<string, object> defs, string refBase)
        {
            var properties = new Dictionary<string, object>(StringComparer.Ordinal);
            var required = new List<object>();
            IEnumerable<(FieldDefinition Field, RecordType Links)> fields = (type.Tag as IRecordKind)?.SchemaFields(type) ?? type.Fields.Select(f => (f, (RecordType)null));
            foreach ((FieldDefinition f, RecordType links) in fields)
            {
                // Hidden fields are never in a record's JSON.
                if (type.Unlisted?.Contains(f.Name) == true) continue;
                RecordType owner = f.Owner ?? type;
                Dictionary<string, object> property = links != null
                    ? WithListDepth(RecordSchema(links, root, defs, refBase), f.Type.ListDepth)
                    : SchemaOf(f.Type, owner.Closure, owner.Module, root, defs, refBase, named: false);
                if (f.Description != null) property["description"] = f.Description;
                if (f.Computed) property["readOnly"] = true;
                properties[f.Name] = property;
                if (!f.Optional && !f.Computed) required.Add(f.Name);
            }
            var schema = new Dictionary<string, object> { ["type"] = "object", ["title"] = type.Name };
            if (type.Description != null) schema["description"] = type.Description;
            schema["properties"] = properties;
            if (required.Count > 0) schema["required"] = required;
            // For structured output (#/$defs/) the schema is strict. An OpenAPI document describes what the server
            // does with a body: other fields are refused only under extra: error; by default they are left out, which
            // "additionalProperties": false would wrongly call invalid.
            if (refBase == "#/$defs/" || type.Extra != ExtraKeys.Drop) schema["additionalProperties"] = type.Extra == ExtraKeys.Keep;
            (type.Tag as IRecordKind)?.DescribeSchema(type, schema);
            return schema;
        }

        private static Dictionary<string, object> SchemaOf(TypeRef t, Scope scope, Module module, RecordType root, Dictionary<string, object> defs, string refBase, bool named)
        {
            if (t.ListDepth > 0) return new Dictionary<string, object> { ["type"] = "array", ["items"] = SchemaOf(t.Item, scope, module, root, defs, refBase, named) };
            if (t.Args != null && t.Inline == null) return RefinedSchema(t.Refined(scope, module), root, defs, refBase);
            switch (t.Inline)
            {
                case RecordType inline: return ObjectSchema(inline, root, defs, refBase);
                case RefinedType refined: return RefinedSchema(refined, root, defs, refBase);
            }
            switch (t.Name)
            {
                case "email": return new Dictionary<string, object> { ["type"] = "string", ["format"] = "email" };
                case "handle": return new Dictionary<string, object> { ["type"] = "string", ["pattern"] = "^@[A-Za-z0-9_][A-Za-z0-9_.-]{0,29}$" };
                case "password": return new Dictionary<string, object> { ["type"] = "string", ["format"] = "password", ["writeOnly"] = true };
                case "uuid": return new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid" };
                case "regex": return new Dictionary<string, object> { ["type"] = "string", ["format"] = "regex" };
                case "port": return new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 65535 };
            }
            if (KScript.Metadata.BasicTypes.Get(t.Name) is { Declarable: true } basic)
            {
                var schema = new Dictionary<string, object>();
                if (basic.JsonType != null) schema["type"] = basic.JsonType;
                if (basic.JsonFormat != null) schema["format"] = basic.JsonFormat;
                return schema;
            }
            if (KScript.Metadata.NativeTypes.Get(t.Name) is KScript.Metadata.NativeTypeInfo native)
            {
                var schema = new Dictionary<string, object> { ["type"] = "string" };
                if (native.JsonFormat != null) schema["format"] = native.JsonFormat;
                if (native.Secret) schema["writeOnly"] = true;
                schema["example"] = native.Example.Trim('\'');
                return schema;
            }
            object resolved;
            try
            {
                resolved = Resolve(t, scope, module);
            }
            catch (KScriptException)
            {
                // Names other packages give meaning to, when they are there.
                return t.Name.ToLowerInvariant() switch
                {
                    "url" or "uri" => new Dictionary<string, object> { ["type"] = "string", ["format"] = "uri" },
                    _ => named ? null : new Dictionary<string, object>(),
                };
            }
            if (resolved is EnumType e)
            {
                var values = new Dictionary<string, object> { ["type"] = "string", ["enum"] = e.Names.Cast<object>().ToList() };
                if (refBase == "#/$defs/") return values;
                defs.TryAdd(e.Name, values);
                return new Dictionary<string, object> { ["$ref"] = refBase + e.Name };
            }
            if (resolved is RefinedType r) return RefinedSchema(r, root, defs, refBase);
            return RecordSchema((RecordType)resolved, root, defs, refBase);
        }

        /// <summary>A reference to a record type's schema, which is added to <paramref name="defs"/> the first time.</summary>
        private static Dictionary<string, object> RecordSchema(RecordType record, RecordType root, Dictionary<string, object> defs, string refBase)
        {
            if (root != null && record == root) return new Dictionary<string, object> { ["$ref"] = "#" };
            if (!defs.ContainsKey(record.Name))
            {
                defs[record.Name] = null;
                defs[record.Name] = ObjectSchema(record, root, defs, refBase);
            }
            return new Dictionary<string, object> { ["$ref"] = refBase + record.Name };
        }

        private static Dictionary<string, object> WithListDepth(Dictionary<string, object> schema, int depth) =>
            depth == 0 ? schema : new Dictionary<string, object> { ["type"] = "array", ["items"] = WithListDepth(schema, depth - 1) };

        /// <summary>The base type's schema, with the rules JSON Schema can say: min and max, pattern, and the plain lists of one_of and not.</summary>
        private static Dictionary<string, object> RefinedSchema(RefinedType type, RecordType root, Dictionary<string, object> defs, string refBase)
        {
            Dictionary<string, object> schema = SchemaOf(type.Base, type.Closure, type.Module, root, defs, refBase, named: false);
            TypeRules rules = type.Rules;
            string kind = schema.TryGetValue("type", out object k) ? k as string : null;
            (string min, string max) = kind switch
            {
                "integer" or "number" => ("minimum", "maximum"),
                "string" when schema.ContainsKey("format") && (string)schema["format"] == "date-time" => (null, null),
                "string" => ("minLength", "maxLength"),
                "array" => ("minItems", "maxItems"),
                _ => (null, null),
            };
            if (min != null && rules.MinText != null && double.TryParse(rules.MinText, NumberStyles.Float, CultureInfo.InvariantCulture, out double lo)) schema[min] = lo;
            if (max != null && rules.MaxText != null && double.TryParse(rules.MaxText, NumberStyles.Float, CultureInfo.InvariantCulture, out double hi)) schema[max] = hi;
            if (rules.PatternText != null) schema["pattern"] = rules.PatternText;
            if (rules.OneOf != null) schema["enum"] = rules.OneOf;
            if (rules.Not != null) schema["not"] = new Dictionary<string, object> { ["enum"] = rules.Not };
            if (type.Description != null) schema["description"] = type.Description;
            return schema;
        }

        #endregion
    }
}

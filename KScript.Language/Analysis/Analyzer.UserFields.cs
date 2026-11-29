using KScript.Metadata;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        private TypeShape usersRecord;
        private bool usersRecordRead;

        /// <summary>
        /// The fields a user has, for <c>fields...: User</c>: the model http.auth.users names, as this file sees it
        /// or as its file in the models folder declares it. Null outside a project, or when users are kept as files
        /// (they take any fields then).
        /// </summary>
        internal TypeShape UsersRecord()
        {
            if (usersRecordRead) return usersRecord;
            usersRecordRead = true;
            return result.UsersRecord = usersRecord = ReadUsersRecord();
        }

        private TypeShape ReadUsersRecord()
        {
            string name = ProjectFor(out _)?.Http.Auth.Users?.Trim();
            if (string.IsNullOrEmpty(name)) return null;

            Symbol symbol = result.RootScope.Lookup(name, int.MaxValue);
            if (symbol?.Shape.Type == KType.Type && symbol.Shape.Instance is TypeShape instance && instance.Fields.Count > 0)
                return instance;

            string file = KScript.Projects.ProjectConfig.ModelFileFor(ProjectFiles((config, d, f, l, ds) => config.ModelFiles(d, f, l, ds)) ?? new List<string>(), name);
            if (file == null || files.ReadText(file) is not string text) return null;
            MarkupElement model = MarkupParser.Parse(new SourceText(text), MarkupParser.KindFromPath(file), file).DescendantElements()
                .FirstOrDefault(e => e.Name == "model" && e.GetAttributeValue("name")?.Trim() == name);
            if (model == null) return null;
            var shape = new TypeShape(KType.Record) { Name = name };
            foreach (MarkupElement field in TypeBody.Fields(model))
            {
                string written = field.GetAttributeValue("name")?.Trim();
                if (string.IsNullOrEmpty(written)) continue;
                bool optional = written.EndsWith('?');
                string fieldName = written.TrimEnd('?').TrimEnd();
                string type = field.GetAttributeValue("type")?.Trim();
                shape.Fields[fieldName] = new FieldInfo(fieldName, type != null ? TypeInference.ShapeOfTypeName(type) ?? TypeShape.Unknown : TypeShape.Unknown, null,
                    field.Documentation, type, optional);
            }
            return shape;
        }

        /// <summary>True when a command or method sets a user's fields with its named values: <c>fields...: User</c>.</summary>
        internal static bool TakesUserFields(CallableInfo callable) => UserFieldsParameter(callable) != null;

        internal static ParameterInfo UserFieldsParameter(CallableInfo callable) =>
            callable?.Signatures.FirstOrDefault()?.Parameters.FirstOrDefault(p => p.Variadic && p.Type?.Trim() == DataColumns.UserFields);

        /// <summary>The fields a user can be given: the model's own, without the password, which only its hash fills.</summary>
        internal static IEnumerable<FieldInfo> SettableUserFields(TypeShape record) =>
            record.Fields.Values.Where(f => f.DeclaredType?.Trim() != "password" && !DataColumns.IsRelation(f));

        /// <summary>
        /// <c>@register($email, $password, nmae: 'Joan')</c> and <c>@users()->update($id, nmae: 'Joan')</c>: each named
        /// value is a field of the users model, of that field's type.
        /// </summary>
        private void CheckUserFields(CallableInfo callable, IReadOnlyList<ArgumentNode> args, ExpressionRegion region)
        {
            if (args == null || region == null || UsersRecord() is not TypeShape record) return;
            var own = callable.Signatures.FirstOrDefault()?.Parameters.Where(p => !p.Variadic).Select(p => p.Name).ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>();
            string[] known = SettableUserFields(record).Select(f => f.Name).ToArray();
            foreach (ArgumentNode a in args)
            {
                if (a.Name == null || own.Contains(a.Name)) continue;
                CheckColumnName(record.Name, a.Name, region.Source.ToSource(a.NameSpan), "field", known, DiagnosticSeverity.Error);
                if (known.Contains(a.Name, StringComparer.Ordinal) && record.Fields.TryGetValue(a.Name, out FieldInfo field)) CheckFieldValue(record, field, a.Value, region);
            }
        }
    }
}

using KScript.Metadata;
using KScript.Runtime;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// <c>.ahead</c> and <c>.behind</c> (see <see cref="Neighbours"/>): on a type whose values keep their type (it has
    /// methods or a factory), the values after and before this one in the typed list it was read into. They are typed as
    /// the type at the top of the with chain, with ? because the ends have none, so <c>.behind.apply(1)</c> is a
    /// maybe-null warning and <c>.behind is NumberEntry</c> narrows. They are read inside the family's own methods only:
    /// anywhere else they are an error, in the run's words, as the run only keeps them for types whose methods read them.
    /// </summary>
    public sealed partial class Analyzer
    {
        /// <summary>A type made from one with neighbours shares the same two fields, so they are typed as the top type.</summary>
        private static void CopyNeighbours(TypeShape from, TypeShape to)
        {
            foreach (string name in new[] { Neighbours.Ahead, Neighbours.Behind })
                if (from.Fields.TryGetValue(name, out FieldInfo field) && !to.Fields.ContainsKey(name)) to.Fields[name] = field;
        }

        /// <summary>Gives the type its two neighbour fields when its values keep their type and it hasn't them from its base.</summary>
        private void AddNeighbours(MarkupElement e, TypeShape shape)
        {
            if (shape.Fields.ContainsKey(Neighbours.Ahead)) return;
            if (shape.Methods.Count == 0 && e.GetAttribute(TypeFactory.Rule) == null) return;
            TypeShape root = shape;
            string rootName = shape.Name;
            var seen = new HashSet<MarkupElement> { e };
            for (MarkupElement at = e; WithNames(at).FirstOrDefault() is string parent;)
            {
                if (TypeElementNamed(TypeInference.WithoutTypeArguments(parent)) is not MarkupElement next || !seen.Add(next)
                    || !result.DeclaredTypes.TryGetValue(next, out TypeShape nextShape) || nextShape.RefinementBase == null) break;
                root = nextShape;
                rootName = nextShape.Name;
                at = next;
            }
            foreach (string name in new[] { Neighbours.Ahead, Neighbours.Behind })
                shape.Fields[name] = new FieldInfo(name, root, null, Neighbours.Description(name), rootName + "?", optional: true) { MayBeNull = true, Generated = true };
        }

        /// <summary>True for a field that is a type's neighbour (<c>.ahead</c>, <c>.behind</c>) rather than a value's own.</summary>
        internal static bool IsNeighbour(FieldInfo field) => field.Generated && field.Symbol == null && Neighbours.IsName(field.Name) && field.Description == Neighbours.Description(field.Name);

        /// <summary>
        /// <c>$button.ahead</c> outside the type's methods, or <c>.ahead</c> in a method of another type: an error, as the
        /// run keeps neighbours only for the types whose own methods read them.
        /// </summary>
        private bool CheckNeighbour(TypeShape target, MemberNode member, ExpressionRegion region, Scope scope)
        {
            if (!target.Fields.TryGetValue(member.Name, out FieldInfo field) || !IsNeighbour(field)) return false;
            int at = region.Source.ToSource(member.NameSpan.Start);
            if (ThisAt(scope, at) is TypeShape self && self.Fields.TryGetValue(member.Name, out FieldInfo own) && own.DeclaredType == field.DeclaredType) return true;
            string root = field.DeclaredType.TrimEnd('?');
            Report(region.Source.ToSource(member.NameSpan), DiagnosticSeverity.Error, DiagnosticCodes.UnknownField,
                Neighbours.NotRead(root, member.Name));
            return true;
        }

        /// <summary>
        /// <c>BackspaceEntry('&lt;')-&gt;undoes()</c>, or the same through a variable last set by the call: a method that
        /// reads <c>.ahead</c> or <c>.behind</c> on a value made on its own, which has no list, so the run stops in it.
        /// </summary>
        private void CheckMadeAlone(MethodCallNode call, TypeShape receiver, ExpressionRegion region)
        {
            if (!receiver.Fields.TryGetValue(Neighbours.Ahead, out FieldInfo ahead) || !IsNeighbour(ahead)) return;
            Symbol method = receiver.Methods.TryGetValue(call.Name, out Symbol own) ? own : null;
            if (method?.DeclaringElement is not MarkupElement fn || !Neighbours.Mentions(fn)) return;
            ExprNode made = call.Target;
            if (made is VariableNode variable && region.Scope?.Lookup(variable.Name, region.Source.ToSource(variable.Span.Start)) is Symbol symbol
                && symbol.Kind == SymbolKind.Variable)
                made = LastAssignment(symbol, region.Source.ToSource(variable.Span.Start)).Value;
            if (made is not CallNode { Callee: IdentifierNode type } || type.Name != receiver.Name) return;
            string root = ahead.DeclaredType.TrimEnd('?');
            Report(region.Source.ToSource(call.NameSpan), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                Neighbours.MadeAlone(call.Name, receiver.Name, root, Neighbours.FirstRead(fn)));
        }

        /// <summary>True when completion after <c>$value.</c> may offer this field here: a neighbour only inside its family's methods.</summary>
        internal static bool OffersField(FieldInfo field, TypeShape self) =>
            !IsNeighbour(field) || self != null && self.Fields.TryGetValue(field.Name, out FieldInfo own) && own.DeclaredType == field.DeclaredType;
    }
}

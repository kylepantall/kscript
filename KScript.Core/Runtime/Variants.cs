using KScript.Metadata;

namespace KScript.Runtime
{
    public sealed partial class Interpreter
    {
        /// <summary>
        /// The variant <paramref name="name"/> of <paramref name="parent"/>: a type made directly from it, declared in the
        /// parent's own file, in a project native type file, or in any file this run has loaded. Fails with the same
        /// words as the editor's check when no type has the name, or when the type isn't made from the parent.
        /// </summary>
        internal RefinedType FindVariant(RefinedType parent, string name)
        {
            object found = null;
            if (parent.Closure?.TryGet(name, out found) != true)
            {
                found = null;
                if (ProjectExtensionsFor(parent.Module)?.NativeScope is Scope natives && natives.TryGet(name, out object native)) found = native;
            }
            if (found is not RefinedType { } typed || typed.BaseRefinement != parent)
            {
                // A child in a file loaded since (an import of the script that calls the parent) has the name too.
                foreach (Module module in modulesByPath.Values.ToList())
                {
                    if (module.Exports.TryGetValue(name, out object exported) && exported is RefinedType child && child.BaseRefinement == parent)
                    {
                        found = child;
                        break;
                    }
                }
            }
            switch (found)
            {
                case RefinedType child when child.BaseRefinement == parent:
                    return child;
                case null:
                    IEnumerable<string> known = modulesByPath.Values.SelectMany(m => m.Exports).Where(e => e.Value is RefinedType).Select(e => e.Key)
                        .Concat(parent.Closure?.Names().Where(n => parent.Closure.TryGet(n, out object v) && v is RefinedType) ?? Enumerable.Empty<string>());
                    throw new KScriptException(TypeVariants.NotDeclared(parent.Name, name, known), ErrorTypes.Type);
                default:
                    string made = found is RefinedType other ? other.Base.ToString() : null;
                    throw new KScriptException(TypeVariants.NotAChild(parent.Name, name, made), ErrorTypes.Type);
            }
        }
    }
}

using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        /// <summary>
        /// Names the file's doc comments point at (<see cref="DocComment.MentionsIn"/>: <c>@see @welcome</c>,
        /// <c>Use @welcome instead.</c>, an example's <c>@greet('Kyle')</c>, <c>@throws NotFound</c>) become references
        /// to what they name, so Cmd+click, find references and rename reach them. They run after the unused checks
        /// and are marked <see cref="SymbolReference.InDocComment"/>: a mention is not a call.
        /// </summary>
        private void LinkDocMentions()
        {
            foreach (DocMention mention in DocComment.MentionsIn(source.Text, result.Markup.Syntax == SourceSyntax.Code))
            {
                Symbol named = result.ScopeAt(mention.Start).Lookup(mention.Name, mention.Start, includeMethods: true);
                if (named == null || named.Kind is not (SymbolKind.Function or SymbolKind.Constant or SymbolKind.Import))
                {
                    continue;
                }
                if (mention.Member != null)
                {
                    // @accounts.sign_in: the import, then its member.
                    if (named.Kind != SymbolKind.Import || !named.Members.TryGetValue(mention.Member, out Symbol member))
                    {
                        continue;
                    }
                    result.References.Add(new SymbolReference(named, new TextSpan(mention.Start, mention.Name.Length), false, false) { InDocComment = true });
                    result.References.Add(new SymbolReference(member, new TextSpan(mention.MemberStart, mention.Member.Length), false, false) { InDocComment = true });
                    continue;
                }
                result.References.Add(new SymbolReference(named, new TextSpan(mention.Start, mention.Name.Length), false, false) { InDocComment = true });
            }
        }
    }
}

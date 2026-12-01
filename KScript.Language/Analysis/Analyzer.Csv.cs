using KScript.Metadata;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        /// <summary>
        /// A <c>```csv</c> block where another type is declared, such as <c>const data: int[] = ```csv</c>: the block is
        /// csv text, not that type, so it is an error with a fix that reads the cells into it. True when the node is a
        /// csv block, so the caller checks nothing more.
        /// </summary>
        private bool CheckCsvBlock(ExprNode node, string type, DecodedText sourceText)
        {
            if (node is not LiteralNode { Kind: LiteralKind.String } block || StringBlock.ValueType(block.FenceTag) != KType.Csv) return false;
            string declared = TypeText.WithoutOptional(type ?? string.Empty).Trim();
            if (declared is "" or KType.Csv or KType.String or KType.Any) return true;
            List<object> lines;
            try { lines = KScript.Runtime.Csv.Read(null, new StringReader(block.Value), header: false); }
            catch (KScript.Runtime.KScriptException) { return true; } // the block's own check reports it
            bool header = lines.Count > 1 && ((List<object>)lines[0]).Any(cell => !NumberText.IsNumber(((string)cell).Trim()));
            bool oneColumn = lines.All(line => ((List<object>)line).Count == 1);
            bool list = TypeText.IsList(declared);
            string item = list ? declared.Substring(0, declared.Length - 2) : declared;
            string flag = header ? string.Empty : "not header, ";
            // One cell a line is a list of values; more are rows, each a record of a type such as Price.
            string read = oneColumn || !char.IsUpper(item[0])
                ? $"->column(0, {flag}as: '{item}[]')"
                : $"->rows({flag}as: {item})";
            TextSpan at = sourceText.ToSource(block.Span);
            // The opening ```csv is marked, not every line of data under it.
            int firstLine = source.Text.IndexOf('\n', at.Start, at.Length);
            TextSpan opening = firstLine < 0 ? at : TextSpan.FromBounds(at.Start, source.Text[firstLine - 1] == '\r' ? firstLine - 1 : firstLine);
            Report(opening, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                $"This ```csv block is csv text, not {declared}: its {lines.Count} line{(lines.Count == 1 ? "" : "s")} are rows of text cells. Read them with {read}, or declare it as csv.",
                new[] { new QuickFix($"Read the cells with {read}", new TextChange(new TextSpan(at.End, 0), read)) });
            return true;
        }
    }
}

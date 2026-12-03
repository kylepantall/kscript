using System.Globalization;

namespace KScript.Syntax.Text
{
    /// <summary>
    /// The one reader of a mask's layout, for the run and the editor alike: its lines, without the blank lines around
    /// them or the indentation every line shares, each split into characters (a character is what a reader sees,
    /// so an emoji is one).
    /// </summary>
    public static class MaskLayout
    {
        public static List<string[]> Lines(string layout)
        {
            List<string> lines = layout.Replace("\r\n", "\n").Split('\n').ToList();
            // Blank lines at either end aren't part of the picture.
            while (lines.Count > 0 && lines[0].Trim().Length == 0) lines.RemoveAt(0);
            while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
            int shared = lines.Where(line => line.Trim().Length > 0)
                .Select(line => line.Length - line.TrimStart(' ', '\t').Length).DefaultIfEmpty(0).Min();
            return lines.Select(line => Characters(line.Length >= shared ? line.Substring(shared) : string.Empty).ToArray()).ToList();
        }

        private static IEnumerable<string> Characters(string line)
        {
            TextElementEnumerator walk = StringInfo.GetTextElementEnumerator(line);
            while (walk.MoveNext()) yield return walk.GetTextElement();
        }
    }
}

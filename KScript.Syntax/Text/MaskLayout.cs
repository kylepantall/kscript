using System.Globalization;

namespace KScript.Syntax.Text
{
    /// <summary>
    /// The one reader of a mask's layout, for the run and the editor alike. A layout is one or more layers, each a
    /// picture of lines, with a blank line between layers (a 3D mask). The blank lines around the picture and the
    /// indentation every line shares aren't part of it, and each line is split into characters (a character is what
    /// a reader sees, so an emoji is one).
    /// </summary>
    public static class MaskLayout
    {
        /// <summary>
        /// The layout's layers, each a list of lines, each line its characters. <paramref name="keepIndentation"/> keeps
        /// the indentation the lines share, for text being searched rather than a picture.
        /// </summary>
        public static List<List<string[]>> Layers(string layout, bool keepIndentation = false)
        {
            List<string> lines = layout.Replace("\r\n", "\n").Split('\n').ToList();
            // Blank lines at either end aren't part of the picture.
            while (lines.Count > 0 && lines[0].Trim().Length == 0) lines.RemoveAt(0);
            while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
            int shared = keepIndentation ? 0 : Shared(lines);
            var layers = new List<List<string[]>>();
            var layer = new List<string[]>();
            foreach (string line in lines)
            {
                if (line.Trim().Length == 0)
                {
                    // One blank line or several: the next layer starts.
                    if (layer.Count > 0) layers.Add(layer);
                    layer = new List<string[]>();
                    continue;
                }
                layer.Add(Characters(line.Length >= shared ? line.Substring(shared) : string.Empty).ToArray());
            }
            if (layer.Count > 0) layers.Add(layer);
            return layers;
        }

        /// <summary>How much indentation every line that isn't blank shares.</summary>
        public static int Shared(IEnumerable<string> lines) => lines.Where(line => line.Trim().Length > 0)
            .Select(line => line.Length - line.TrimStart(' ', '\t').Length).DefaultIfEmpty(0).Min();

        private static IEnumerable<string> Characters(string line)
        {
            TextElementEnumerator walk = StringInfo.GetTextElementEnumerator(line);
            while (walk.MoveNext()) yield return walk.GetTextElement();
        }
    }
}

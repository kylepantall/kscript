using System.Text;

using KScript.Language.Formatting;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Tests
{
    /// <summary>
    /// The .kscript formatter. Every case is checked three ways: the output is what we expect, formatting it again
    /// changes nothing, and the parser reads the same program from both (so formatting never changes meaning).
    /// </summary>
    public class CodeFormatterTests
    {
        private static string Fmt(string text, FormatOptions options = null)
        {
            FormatResult result = Formatter.Format(text, "test.kscript", options);
            Assert.True(result.Succeeded, result.Error);
            AssertSame(text, result.Text);
            FormatResult again = Formatter.Format(result.Text, "test.kscript", options);
            Assert.True(again.Succeeded, again.Error);
            Assert.Equal(result.Text, again.Text);
            return result.Text;
        }

        [Theory]
        // Short enums go on one line, with commas, however they were written.
        [InlineData("enum Color {\n  red\n  blue\n}\n", "enum Color { red, blue }\n")]
        [InlineData("enum Color {\n  red,\n  blue,\n}\n", "enum Color { red, blue }\n")]
        [InlineData("enum Color {red,blue}\n", "enum Color { red, blue }\n")]
        // Past the print width: one value per line, no commas, as a type's fields are.
        [InlineData("enum Phonetic { alpha, bravo, charlie, delta, echo_value, foxtrot, golf, hotel, india, juliet }\n",
            "enum Phonetic {\n  alpha\n  bravo\n  charlie\n  delta\n  echo_value\n  foxtrot\n  golf\n  hotel\n  india\n  juliet\n}\n")]
        // Indented inside a block, the values indent one more level.
        [InlineData("if true {\n  enum Size { small, medium, large, extra_large, extra_extra_large, the_largest_one_of_all }\n}\n",
            "if true {\n  enum Size {\n    small\n    medium\n    large\n    extra_large\n    extra_extra_large\n    the_largest_one_of_all\n  }\n}\n")]
        // A comment among the values keeps them as written.
        [InlineData("enum Color {\n  red // warm\n  blue\n}\n", "enum Color {\n  red // warm\n  blue\n}\n")]
        public void EnumsFitOnOneLineOrTakeOneValuePerLine(string source, string expected) => Assert.Equal(expected, Fmt(source));

        [Theory]
        // A one-line if stays on its line, in a block too, with its arrow spaced like any other.
        [InlineData("if $ready => @greet('Ada')\n", "if $ready => @greet('Ada')\n")]
        [InlineData("if $ready=>echo 'yes'\n", "if $ready => echo 'yes'\n")]
        [InlineData("for x in [1, 2] {\nif $x == 1 => continue\necho $x\n}\n", "for x in [1, 2] {\n  if $x == 1 => continue\n  echo $x\n}\n")]
        [InlineData("if $a => echo 'a'\nelif $b => echo 'b'\nelse => echo 'c'\n", "if $a => echo 'a'\nelif $b => echo 'b'\nelse => echo 'c'\n")]
        [InlineData("if $a {\n  echo 'a'\n}\nelse => echo 'c'\n", "if $a {\n  echo 'a'\n} else => echo 'c'\n")]
        // Two statements after the arrow: the second was never part of the if, so it gets its own line.
        [InlineData("if $a => echo 'a'; echo 'b'\n", "if $a => echo 'a'\necho 'b'\n")]
        public void OneLineIfStaysOnOneLine(string source, string expected) => Assert.Equal(expected, Fmt(source));

        [Theory]
        // A file path is one value: its / never gets spaces, and its braces aren't a block.
        [InlineData("$lines = @read_lines(./data/input.txt)\n", "$lines = @read_lines(./data/input.txt)\n")]
        [InlineData("$lines = @read_lines( ./data/input.txt )\n", "$lines = @read_lines( ./data/input.txt )\n")]
        [InlineData("$p = ./data + 'input.txt'\n", "$p = ./data + 'input.txt'\n")]
        [InlineData("echo 10 / 2 + ./a.txt\n", "echo 10 / 2 + ./a.txt\n")]
        [InlineData("$rates = @read_json(../shared/rates.json)\n", "$rates = @read_json(../shared/rates.json)\n")]
        [InlineData("$notes = @read_text(~/notes.md)\n", "$notes = @read_text(~/notes.md)\n")]
        [InlineData("$day = @read_text(./days/day{ $n }.txt)\n", "$day = @read_text(./days/day{ $n }.txt)\n")]
        [InlineData("$here = ./\n", "$here = ./\n")]
        public void FilePathsStayAsWritten(string source, string expected) => Assert.Equal(expected, Fmt(source));

        [Fact]
        public void RegexFormattingPreservesQuantifiersAndLiteralSpaces()
        {
            const string source = "pattern=/^[a-f0-9]{8}[ ]{2}$/i\nquotient=(8 / 2) / 2\n";
            string formatted = Fmt(source);
            Assert.Contains("/^[a-f0-9]{8}[ ]{2}$/i", formatted);
            Assert.Contains("(8 / 2) / 2", formatted);
            Assert.False(CodeMeaning.Same(CodeParser.Parse(source),
                CodeParser.Parse(source.Replace("{8}", "{ 8 }")), out _));
        }

        [Fact]
        public void ALineEndingInARegexAfterAValueWordEndsTheStatement()
        {
            // The lexer, parser and formatter share one rule for where a regex starts: after or, return and the rest.
            string formatted = Fmt("fn pick(y: any) {\n  $x = $y or /re/\n  return /re/\n}\n$z = 1\n");
            Assert.Contains("  $x = $y or /re/\n  return /re/\n", formatted);
            Assert.True(KScript.Syntax.Grammar.StatementLines.EndsWithContinuation("$x = $y or"));
            Assert.False(KScript.Syntax.Grammar.StatementLines.EndsWithContinuation("$x = $y or /re/"));
            Assert.False(KScript.Syntax.Grammar.StatementLines.EndsWithContinuation("return /re/"));
            Assert.True(KScript.Syntax.Grammar.StatementLines.EndsWithContinuation("$x = 8 /"));
        }

        private static void AssertSame(string before, string after)
        {
            MarkupDocument original = CodeParser.Parse(before.TrimStart('﻿'));
            MarkupDocument formatted = CodeParser.Parse(after);
            if (CodeMeaning.Same(original, formatted, out string difference)) return;

            var oldBlocks = CodeFormatter.ComponentHtmlBlocks(original).ToList();
            var newBlocks = CodeFormatter.ComponentHtmlBlocks(formatted).ToList();
            Assert.Equal(oldBlocks.Count, newBlocks.Count);
            for (int i = 0; i < oldBlocks.Count; i++)
            {
                string oldHtml = oldBlocks[i].Block.Value, newHtml = newBlocks[i].Block.Value;
                if (oldHtml != newHtml) FormatterTests.AssertSameMeaning(oldHtml, newHtml, DocumentKind.Page);
            }

            bool same = CodeMeaning.Same(WithoutHtml(original, oldBlocks), WithoutHtml(formatted, newBlocks), out difference);
            Assert.True(same, difference);
        }

        private static MarkupDocument WithoutHtml(MarkupDocument document, List<(DecodedText Value, StringBlock Block)> blocks)
        {
            var source = new StringBuilder(document.Source.Text);
            foreach (var (value, block) in blocks.OrderByDescending(item => item.Value.ToSource(item.Block.ContentStart)))
            {
                TextSpan content = value.ToSource(TextSpan.FromBounds(block.ContentStart, block.ContentEnd));
                source.Remove(content.Start, content.Length);
            }
            return CodeParser.Parse(source.ToString());
        }

        private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

        private static FormatOptions Without(Action<FormatOptions> off)
        {
            FormatOptions o = new FormatOptions();
            off(o);
            return o;
        }

        [Fact]
        public void FormatsComponentFencesAndPreservesRawContent()
        {
            string input = Lines(
                "fn render(): Component {",
                "  return ```html",
                "      <div>",
                "      <p>Hello <strong>there</strong>!</p>",
                "      <textarea> one  ",
                "   two</textarea>",
                "      </div>",
                "  ```",
                "}");
            string expected = Lines(
                "fn render(): Component {",
                "  return ```html",
                "  <div>",
                "    <p>Hello <strong>there</strong>!</p>",
                "    <textarea> one  ",
                "   two</textarea>",
                "  </div>",
                "  ```",
                "}");

            FormatResult result = Formatter.Format(input, "component.kscript");
            Assert.True(result.Succeeded, result.Error);
            Assert.Equal(expected, result.Text);
            Assert.Equal(expected, Formatter.Format(expected, "component.kscript").Text);
            AssertSame(input, result.Text);
        }

        [Fact]
        public void FormatDirectivesAndLiteralFencesKeepTheirContents()
        {
            string source = Lines(
                "fn literal(): string => ```html",
                "  <div>",
                "<p>Literal</p>",
                "  </div>",
                "```",
                "",
                "// kscript-fmt-ignore",
                "fn ignored(): Component => ```html",
                " <div>",
                "<p>Verbatim</p>",
                " </div>",
                "```",
                "",
                "fn incomplete(): Component => ```html",
                "<div",
                "```");

            Assert.Equal(source, Fmt(source));
        }

        [Fact]
        public void ARegexAtTheEndOfALineDoesntContinueIt()
        {
            string code = Lines("type Sku with [string] {", "  pattern: /^[A-Z]{3}-\\d{4}$/", "  min: 1", "}",
                "$r = /a\\//", "$x = 1", "$half = $x /", "  2", "$both = $x / 2 /", "  3", "$f = fn() => [/a/, /b/]", "$list = [", "  /a/", "]", "fn re() {", "  return /x/", "}", "$y = 2");
            Assert.Equal(code, Fmt(code));
            Assert.Equal(code, Fmt(code.Replace("\n  min: 1", "\n      min: 1")));
        }

        [Fact]
        public void IndentsContinuedCastsAndCompletesAnOptionalCastAtTheLineEnd()
        {
            string input = Lines("$a = $v as", "int", "$b = $v", "as int?", "$as = 1", "@next()");
            Assert.Equal(Lines("$a = $v as", "  int", "$b = $v", "  as int?", "$as = 1", "@next()"), Fmt(input));
        }

        [Fact]
        public void IndentsBlocksByNesting()
        {
            string input = "$x = 1\nif $x > 0 {\n      for i in 1..3 {\necho $i\n}\n}\n";
            Assert.Equal(Lines(
                "$x = 1",
                "if $x > 0 {",
                "  for i in 1..3 {",
                "    echo $i",
                "  }",
                "}"), Fmt(input));
        }

        [Fact]
        public void ConditionalThrowPayloadsUseMapSpacingAndIndentation()
        {
            Assert.Equal(Lines("throw if $fallback->is_blank() // rethrow", "if $ready {", "  echo 'ok'", "}"),
                Fmt(Lines("throw if $fallback->is_blank() // rethrow", "if $ready{echo 'ok'}")));
            Assert.Equal(Lines("throw if $failed { type: 'Network', code: $reply.code }"),
                Fmt("throw if $failed{type:'Network',code:$reply.code}"));
            Assert.Equal(Lines("throw if @failed() {", "  type: 'Network',", "  message: 'Request failed'", "  details: {", "    code: $reply.code", "  }", "}"),
                Fmt(Lines("throw if @failed(){", "type:'Network',", "     message:'Request failed'", "details:{", " code:$reply.code", "}", "}")));
        }

        [Fact]
        public void UsesTabsAndIndentSize()
        {
            string input = "if yes {\necho 1\n}\n";
            Assert.Equal("if yes {\n    echo 1\n}\n", Fmt(input, new FormatOptions { IndentSize = 4 }));
            Assert.Equal("if yes {\n\techo 1\n}\n", Fmt(input, new FormatOptions { UseTabs = true }));
        }

        [Fact]
        public void OpensOneLineBlocksAndSplitsStatements()
        {
            Assert.Equal(Lines(
                "for i in 1..3 {",
                "  echo $i",
                "}",
                "$a = 1",
                "$b = 2"), Fmt("for i in 1..3 { echo $i }\n$a = 1; $b = 2;\n"));
        }

        [Fact]
        public void StatementPerLineOffKeepsLines()
        {
            string input = "for i in 1..3 { echo $i }\n$a = 1; $b = 2\n";
            Assert.Equal(input, Fmt(input, Without(o => o.StatementPerLine = false)));
        }

        [Fact]
        public void JoinsElseOntoTheClosingBrace()
        {
            string input = "if $a {\necho 1\n}\nelse {\necho 2\n}\ntry {\nx()\n}\ncatch {\necho 3\n}\n";
            Assert.Equal(Lines(
                "if $a {",
                "  echo 1",
                "} else {",
                "  echo 2",
                "}",
                "try {",
                "  x()",
                "} catch {",
                "  echo 3",
                "}"), Fmt(input));
            Assert.Contains("}\nelse {", Fmt(input, Without(o => o.BraceStyle = false)));
        }

        [Fact]
        public void TidiesSpacing()
        {
            Assert.Equal(Lines(
                "$x = add(1, 2)",
                "$m = { a: 1, b: [1, 2] }",
                "$f = (t) => $t",
                "if $x > 1 {",
                "  echo $x // big",
                "}"), Fmt("$x=add(1 ,2)\n$m = {a:1,b:[1,2]}\n$f = (t)=>$t\nif $x > 1{\n  echo $x// big\n}\n"));
        }

        [Fact]
        public void SpacesEveryAssignmentTheLexerReads()
        {
            Assert.Equal(Lines(
                "$seconds ~/= 60",
                "$hour %%= 24",
                "$total += 1",
                "$name ??= 'guest'",
                "$same = $a == $b"), Fmt("$seconds~/=60\n$hour%%=24\n$total+=1\n$name??='guest'\n$same=$a == $b\n"));
        }

        [Fact]
        public void WritesUnionsTightAndSpacesGroupMembers()
        {
            Assert.Equal(Lines(
                "fn find(id|slug: int|uuid) => $id",
                "fn send(to: email, (as: draft|live | template: Template)) => $to",
                "fn publish(as: draft|live = 'live') => $as",
                "model Post {",
                "  status: draft|live",
                "}",
                "fn last(): int|null => null",
                "$x = 'a | b'"),
                Fmt("fn find(id | slug: int | uuid) => $id\nfn send(to: email, (as: draft | live|template: Template)) => $to\nfn publish(as: draft | live = 'live') => $as\nmodel Post {\n  status: draft | live\n}\nfn last(): int | null => null\n$x = 'a | b'\n"));
        }

        [Fact]
        public void SpacingOffKeepsLines()
        {
            string input = "x=add(1 ,2)\n$m = {a:1}\n";
            Assert.Equal(input, Fmt(input, Without(o => o.Spacing = false)));
        }

        [Fact]
        public void KeepsStringsExactly()
        {
            string input = "echo \"a  ,b  {  }   ;  x=1\"\necho 'it''s  :  here'\n$s = \"line one\n   line two\"\n";
            string output = Fmt(input);
            Assert.Contains("\"a  ,b  {  }   ;  x=1\"", output);
            Assert.Contains("   line two\"", output);
        }

        [Fact]
        public void KeepsCommentsAndDocComments()
        {
            string input = "/// Says hello.\nfn hi(name) {\n// inside\n/* a\n   block */\necho \"hi $name\"\n}\n";
            Assert.Equal(Lines(
                "/// Says hello.",
                "fn hi(name) {",
                "  // inside",
                "  /* a",
                "     block */",
                "  echo \"hi $name\"",
                "}"), Fmt(input));
        }

        [Fact]
        public void CollapsesBlankLines()
        {
            string input = "$a = 1\n\n\n\n$b = 2\nif yes {\n\necho 1\n\n}\n\n\n";
            Assert.Equal("$a = 1\n\n$b = 2\nif yes {\n  echo 1\n}\n", Fmt(input));
            Assert.Equal("$a = 1\n\n\n$b = 2\nif yes {\n  echo 1\n}\n", Fmt(input, new FormatOptions { MaxBlankLines = 2 }));
        }

        [Fact]
        public void TrimsTrailingWhitespaceAndEndsWithANewline()
        {
            Assert.Equal("$a = 1\n$b = 2\n", Fmt("$a = 1   \n$b = 2"));
            Assert.Equal("$a = 1\n$b = 2", Fmt("$a = 1\n$b = 2", Without(o => o.FinalNewline = false)));
            Assert.Equal("$a = 1   \n", Fmt("$a = 1   \n", Without(o => o.TrimTrailingWhitespace = false)));
        }

        [Fact]
        public void IndentsContinuationLines()
        {
            string input = "$total = $a +\n$b\n$list = [1, 2]\n|> map((n) => $n * 2)\n";
            Assert.Equal(Lines(
                "$total = $a +",
                "  $b",
                "$list = [1, 2]",
                "  |> map((n) => $n * 2)"), Fmt(input));
        }

        [Fact]
        public void IndentsArrowCatchContinuations()
        {
            Assert.Equal(Lines(
                "fn recover() => @load()",
                "  catch Validation =>",
                "  $err.message"), Fmt("fn recover() => @load()\ncatch Validation =>\n$err.message"));
        }

        [Theory]
        [InlineData("model", "Note", "timestamps, index: [user_id], hidden: [user_id]")]
        [InlineData("type", "Note", "fields: 'user_id: string'")]
        [InlineData("error", "Unavailable", "status: 503")]
        [InlineData("job", "SendNotice", "queue: 'mail', tries: 3")]
        public void DeclarationOptionsAreJoinedToTheName(string declaration, string name, string options)
        {
            string expected = Lines($"{declaration} {name}({options}) {{", "  user_id: string", "}");
            string spaced = expected.Replace(name + "(", name + " \t (");
            Assert.Equal(expected, Fmt(spaced));
            string xml = ScriptConverter.Convert(spaced, "declaration.kscript").Text;
            Assert.Equal(ScriptConverter.Convert(expected, "declaration.kscript").Text, xml);
            FormatResult formattedXml = Formatter.Format(xml, "declaration.ks.xml");
            Assert.True(formattedXml.Succeeded, formattedXml.Error);
            Assert.Equal(xml, formattedXml.Text);
        }

        [Fact]
        public void JoinsAFunctionSignatureAndTypeAnnotationsWithoutChangingTheirMeaning()
        {
            string expected = Lines("fn greet(): string(min: 1) {", "  $who: string(min: 1) = 'hello'", "  return $who", "}",
                "type Person {", "  names: string(min: 1)[](max: 5)", "}", "enum Size { small, large }");
            string spaced = expected.Replace("greet(", "greet (").Replace("string(", "string (").Replace("[](", "[] (");
            Assert.Equal(expected, Fmt(spaced));
        }

        [Fact]
        public void KeepsTrailingCommaInMultilineModelOptions()
        {
            const string input = "model Attachments(\n    timestamps,\n    soft_deletes,\n) {\n  name: string\n}\n";
            Assert.Equal(Lines("model Attachments(", "  timestamps,", "  soft_deletes,", ") {", "  name: string", "}"), Fmt(input));
        }

        [Fact]
        public void LaysOutLongAndPartlySplitModelOptions()
        {
            string shortHeader = Lines("model Attachments(timestamps, soft_deletes) {", "  name: string", "}");
            string multiline = Lines("model Attachments(", "  timestamps,", "  soft_deletes,", ") {", "  name: string", "}");
            FormatOptions narrow = new FormatOptions { PrintWidth = 40 };
            Assert.Equal(shortHeader, Fmt(shortHeader));
            // A comma before ) on one line is an error, not a request to wrap: the formatter leaves the file to its fix.
            FormatResult trailing = Formatter.Format(shortHeader.Replace("soft_deletes)", "soft_deletes,)", StringComparison.Ordinal), "test.kscript");
            Assert.False(trailing.Succeeded);
            Assert.Contains("Nothing follows this comma", trailing.Error, StringComparison.Ordinal);
            Assert.Equal(multiline, Fmt(shortHeader, narrow));
            Assert.Equal(multiline, Fmt(multiline, narrow));

            string partial = Lines("model Attachments(timestamps, // Set the creation date", "  unique: [name, author]) {", "  name: string", "  author: string", "}");
            Assert.Equal(Lines("model Attachments(", "  timestamps, // Set the creation date", "  unique: [name, author],", ") {", "  name: string", "  author: string", "}"), Fmt(partial));
            Assert.StartsWith(Lines("model Attachments(timestamps, // Set the creation date", "  unique: [name, author]) {"), Fmt(partial, Without(o => o.WrapAttributes = false)));
        }

        [Fact]
        public void IndentsArgumentListsAndArrays()
        {
            string input = "$x = call(\n1,\n2\n)\n$list = [\n1,\n2,\n]\n";
            Assert.Equal(Lines(
                "$x = call(",
                "  1,",
                "  2",
                ")",
                "$list = [",
                "  1,",
                "  2,",
                "]"), Fmt(input));
        }

        [Fact]
        public void WrapsLongArgumentLists()
        {
            string input = "$x = call(\"" + new string('a', 50) + "\", \"" + new string('b', 50) + "\", \"" + new string('c', 30) + "\")\n";
            string output = Fmt(input);
            Assert.StartsWith("$x = call(\n  \"aaa", output);
            Assert.Contains("\n  \"" + new string('c', 30) + "\"\n)\n", output);
            Assert.Equal(input, Fmt(input, Without(o => o.WrapAttributes = false)));
        }

        [Fact]
        public void LeavesMatchValuesOnTheirLine()
        {
            string input = "$label = match $n { 1 => \"one\", _ => \"many\" }\n";
            Assert.Equal(input, Fmt(input));
        }

        [Fact]
        public void IndentsTypeAndEnumBlocks()
        {
            string input = "type User {\nname: string\nage: int\n}\nenum Colour { red, green }\n";
            Assert.Equal(Lines(
                "type User {",
                "  name: string",
                "  age: int",
                "}",
                "enum Colour { red, green }"), Fmt(input));
        }

        [Fact]
        public void IndentOffKeepsIndentation()
        {
            string input = "if yes {\n      echo 1\n}\n";
            Assert.Equal(input, Fmt(input, Without(o => o.Indent = false)));
        }

        [Fact]
        public void OffAndOnCommentsKeepARegion()
        {
            string input = "$a=1\n// kscript-fmt: off\n$b   =   2\nif yes {   echo 1 }\n// kscript-fmt: on\n$c=3\n";
            Assert.Equal(Lines(
                "$a = 1",
                "// kscript-fmt: off",
                "$b   =   2",
                "if yes {   echo 1 }",
                "// kscript-fmt: on",
                "$c = 3"), Fmt(input));
        }

        [Fact]
        public void OffRegionEndsWithItsBlock()
        {
            string input = "if yes {\n// kscript-fmt: off\n$b   =   2\n}\n$c=3\n";
            string output = Fmt(input);
            Assert.Contains("\n$b   =   2\n", output);
            Assert.EndsWith("}\n$c = 3\n", output);
        }

        [Fact]
        public void IgnoreCommentKeepsTheNextStatement()
        {
            string input = "// kscript-fmt-ignore\n$grid = [1,0,\n        0,1]\n$x=1\n";
            Assert.Equal(Lines(
                "// kscript-fmt-ignore",
                "$grid = [1,0,",
                "        0,1]",
                "$x = 1"), Fmt(input));
        }

        [Fact]
        public void KeepsLineEndings()
        {
            Assert.Equal("if yes {\r\n  echo 1\r\n}\r\n", Fmt("if yes {\r\necho 1\r\n}\r\n"));
            Assert.Equal("$a = 1\r\n", Fmt("$a = 1\n", new FormatOptions { EndOfLine = EndOfLine.CrLf }));
        }

        [Fact]
        public void FilesWithErrorsAreLeftAlone()
        {
            FormatResult result = Formatter.Format("if yes {\necho 1\n", "test.kscript");
            Assert.False(result.Succeeded);
            Assert.StartsWith("not formatted", result.Error);
        }

        [Fact]
        public void TheMeaningCheckSpotsRealChanges()
        {
            Assert.False(CodeMeaning.Same(CodeParser.Parse("echo \"a b\"\n"), CodeParser.Parse("echo \"a  b\"\n"), out _));
            Assert.False(CodeMeaning.Same(CodeParser.Parse("$x = a b\n"), CodeParser.Parse("$x = ab\n"), out _));
            Assert.False(CodeMeaning.Same(CodeParser.Parse("$a = 1\n$b = 2\n"), CodeParser.Parse("$a = 1\n"), out _));
            Assert.False(CodeMeaning.Same(CodeParser.Parse("// one\n"), CodeParser.Parse("// two\n"), out _));
            Assert.True(CodeMeaning.Same(CodeParser.Parse("$x=add(1 ,2)\n\n"), CodeParser.Parse("$x = add(1, 2)\n"), out _));
        }

        [Fact]
        public void CoversTheRarerCases()
        {
            // Escapes in strings, and a string before a comparison (not an assignment) on a block's line.
            Assert.Equal("if 'a\\' == $x {\n  echo \"q\\\"q\"\n}\n", Fmt("if 'a\\' == $x {\necho \"q\\\"q\"\n}\n"));
            // ??= is an assignment.
            Assert.Equal("$x ??= 1\n", Fmt("$x??=1\n"));
            // An = after echo is text, not an assignment.
            Assert.Equal("echo x=1\n", Fmt("echo x=1\n"));
            // A comment that opens and closes on one line.
            Assert.Equal("$x = 1 /* one */\n/* two\n   three */\n", Fmt("$x = 1 /* one */\n/* two\n   three */\n"));
            // With final_newline off, the file keeps its own ending (shrunk to max_blank_lines).
            Assert.Equal("$a = 1\n\n", Fmt("$a = 1\n\n\n\n", Without(o => o.FinalNewline = false)));
            // An explicit lf turns CRLF into LF.
            Assert.Equal("$a = 1\n", Fmt("$a = 1\r\n", new FormatOptions { EndOfLine = EndOfLine.Lf }));
            // Brackets inside a wrapped list stay with their item.
            string input = "$x = call(inner(1, 2), \"" + new string('a', 60) + "\", \"" + new string('b', 50) + "\")\n";
            Assert.StartsWith("$x = call(\n  inner(1, 2),\n", Fmt(input));
        }

        [Fact]
        public void IgnoreCommentSkipsBlankLinesAndComments()
        {
            string input = "// kscript-fmt-ignore\n\n// why\n$grid = [1,0]\n$x=1\n";
            Assert.Equal("// kscript-fmt-ignore\n\n// why\n$grid = [1,0]\n$x = 1\n", Fmt(input));
            Assert.Equal("$x = 1\n// kscript-fmt-ignore\n", Fmt("$x=1\n// kscript-fmt-ignore\n"));
            Assert.Equal("// kscript-fmt-ignore\n\n$grid = [1,0]\n", Fmt("// kscript-fmt-ignore\n   \n$grid = [1,0]\n"));
        }

        [Fact]
        public void AResultThatMeansSomethingElseIsNotUsed()
        {
            CodeFormatter.Tamper = t => t.Replace("1", "2");
            try
            {
                FormatResult result = Formatter.Format("$x = 1\n", "test.kscript");
                Assert.False(result.Succeeded);
                Assert.Equal("not formatted: tidying this file would change what it does (text changed at line 1). Please report it.", result.Error);
            }
            finally
            {
                CodeFormatter.Tamper = null;
            }
        }

        [Fact]
        public void APartlyFormattedResultSaysWhy()
        {
            // Only the full rules' result is tampered with, so the layout-only pass is used, and the result says so.
            CodeFormatter.Tamper = t => t.Contains("$x = 1") ? t.Replace("1", "2") : t;
            try
            {
                FormatResult result = Formatter.Format("$x=1\n", "test.kscript");
                Assert.Equal("$x=1\n", result.Text);
                Assert.Equal("only partly formatted: the full rules would change what it does (text changed at line 1). Please report it.", result.Warning);
            }
            finally
            {
                CodeFormatter.Tamper = null;
            }
            Assert.Null(Formatter.Format("x=1\n", "test.kscript").Warning);
        }

        [Fact]
        public void ReflowsADocCommentWithAnApostropheAndStillTidiesTheBlock()
        {
            // An apostrophe in a /// description isn't a quote: reflowing the comment used to fail the meaning check,
            // so only the layout was tidied and the closing } stayed on the last field's line.
            Assert.Equal(Lines(
                "/// A sticky note pinned to a board. Ownable keeps it to whoever made it: an",
                "/// account, or a browser that hasn't signed in (see Guests and owners).",
                "/// Deleting a note only marks it, so it can be undone.",
                "model BoardNote extends [Ownable, Timestamps, SoftDeletes] {",
                "  x: number(min: 0) = 40",
                "  todos: TodoItem[] = []",
                "  files: NoteFile[]",
                "}"),
                Fmt(Lines(
                "/// A sticky note pinned to a board. Ownable keeps it to whoever made it: an",
                "/// account, or a browser that hasn't signed in (see Guests and owners). Deleting",
                "/// a note only marks it, so it can be undone.",
                "model BoardNote extends [Ownable, Timestamps, SoftDeletes]{",
                "  x: number(min: 0) = 40",
                "  todos: TodoItem[] = []",
                "  files: NoteFile[]}")));
            Assert.Null(Formatter.Format("/// It's a note that doesn't fit on one line of eighty characters, so it wraps.\nmodel A {\n  x: int}\n", "test.kscript").Warning);
        }

        [Fact]
        public void BreaksALongValidateMessageWithALineJoin()
        {
            string input = Lines("type RetentionPeriod with [duration] {", "  validate: $value >= 1h and $value <= 7d, 'Retention must be between one hour and one week'", "}");
            Assert.Equal(Lines(
                "type RetentionPeriod with [duration] {",
                "  validate: $value >= 1h and $value <= 7d, 'Retention must be between one hour \\",
                "    and one week'",
                "}"), Fmt(input));
            Assert.Null(Formatter.Format(input, "test.kscript").Warning);
            // The \ joins the lines, so the message reads the same as before.
            MarkupElement validate = CodeParser.Parse(Fmt(input)).DescendantElements().First(e => e.Name == "validate");
            Assert.Equal("Retention must be between one hour and one week", validate.GetAttributeValue("message"));
        }

        [Fact]
        public void PutsABlocksClosingBraceOnItsOwnLine()
        {
            Assert.Equal(Lines("model A extends [Timestamps] {", "  x: int = 1", "}"), Fmt(Lines("model A extends [Timestamps]{", "  x: int = 1}")));
            Assert.Equal(Lines("type T {", "  a: int[]", "}"), Fmt(Lines("type T{", "  a: int[]}")));
            Assert.Equal(Lines("fn f() {", "  echo \"hi\"", "}"), Fmt(Lines("fn f(){", "  echo \"hi\"}")));
        }

        [Fact]
        public void TheMeaningCheckReadsADescriptionAsProse()
        {
            Assert.True(CodeMeaning.Same(CodeParser.Parse("/// It's one two\n/// three\nfn f() => 1\n"), CodeParser.Parse("/// It's one\n/// two three\nfn f() => 1\n"), out _));
            Assert.False(CodeMeaning.Same(CodeParser.Parse("/// one two\nfn f() => 1\n"), CodeParser.Parse("/// one three\nfn f() => 1\n"), out _));
            // A blank line or a @tag still starts a new part.
            Assert.Equal("a b\n@param x y", CodeMeaning.Prose("a\nb\n@param x\ny"));
            Assert.Equal("a\nb", CodeMeaning.Prose("a\n\nb"));
        }

        [Fact]
        public void TheMeaningCheckNamesWhatChanged()
        {
            static string Diff(string a, string b)
            {
                Assert.False(CodeMeaning.Same(CodeParser.Parse(a), CodeParser.Parse(b), out string d));
                return d;
            }
            Assert.StartsWith("the result has an error", Diff("$a = 1\n", "if yes {\n"));
            Assert.Equal("<if> became <while> at line 1", Diff("if yes {\n}\n", "while yes {\n}\n"));
            Assert.StartsWith("the attributes of", Diff("Text(size: 1) \"a\"\n", "Text(size: 1, wrap) \"a\"\n"));
            Assert.EndsWith("size changed at line 1", Diff("Text(size: 1) \"a\"\n", "Text(size: 2) \"a\"\n"));
            Assert.Equal("a statement changed kind at line 1", Diff("// note\n", "$x = 1\n"));
        }

        // ---- long lines: => bodies, chains, pipes and comments ---------------------------------------------------

        [Fact]
        public void MovesALongOneLineFunctionsBodyToTheNextLine()
        {
            Assert.Equal(Lines(
                "fn cached(key, compute) =>",
                "  @app_cache()->remember($key, $compute, ttl: $config.cache.ttl ?? '5m')"),
                Fmt(Lines("fn cached(key, compute) => @app_cache()->remember($key, $compute, ttl: $config.cache.ttl ?? '5m')")));
            Assert.Equal(Lines(
                "$double = fn(x) =>",
                "  $x * 2 + $offset_that_has_a_long_name + $another_offset_with_a_long_name"),
                Fmt(Lines("$double = fn(x) => $x * 2 + $offset_that_has_a_long_name + $another_offset_with_a_long_name")));
            // A lambda that is a call's only argument breaks after its => once nothing else fits.
            Assert.Equal(Lines(
                "fn toggle_task(tasks, id) =>",
                "  $tasks->map(fn(t) =>",
                "    $t.id == $id ? $t->set(key: 'done', value: not $t.done) : $t)"),
                Fmt(Lines("fn toggle_task(tasks, id) => $tasks->map(fn(t) => $t.id == $id ? $t->set(key: 'done', value: not $t.done) : $t)")));
            // A short one stays, and so does a match case (its value can't go on the next line).
            Assert.Equal(Lines("fn twice(x) => $x * 2"), Fmt(Lines("fn twice(x) => $x * 2")));
            string match = Lines("$label = match $n { 1 => 'one, which is a long label for the number one', _ => 'many' }");
            Assert.Equal(match, Fmt(match, Without(o => o.WrapAttributes = false)));
            string input = Lines("fn cached(key, compute) => @app_cache()->remember($key, $compute, ttl: $config.cache.ttl)");
            Assert.Equal(input, Fmt(input, Without(o => { o.WrapBodies = false; o.WrapChains = false; o.WrapAttributes = false; })));
        }

        [Fact]
        public void PutsEachCallOfALongChainOnItsOwnLine()
        {
            Assert.Equal(Lines(
                "fn dashboard(user) =>",
                "  @records()",
                "    ->where('owner', $user.id)",
                "    ->sortBy('changed')",
                "    ->filter(fn(r) => @can($user, 'view', $r))",
                "    ->take(20)"),
                Fmt(Lines("fn dashboard(user) => @records()->where('owner', $user.id)->sortBy('changed')->filter(fn(r) => @can($user, 'view', $r))->take(20)")));
            // A short receiver keeps its first call; one call on a plain name is left for its arguments to wrap.
            Assert.Equal(Lines(
                "$x = $s->trim()",
                "  ->replace('a long thing to find', 'a long thing to put in its place')",
                "  ->upper()"),
                Fmt(Lines("$x = $s->trim()->replace('a long thing to find', 'a long thing to put in its place')->upper()")));
            Assert.Equal(Lines(
                "$user->save(",
                "  name: 'A person with a long name',",
                "  email: 'someone@example.com',",
                "  team: 'kscript'",
                ")"),
                Fmt(Lines("$user->save(name: 'A person with a long name', email: 'someone@example.com', team: 'kscript')")));
            // A call that is itself split over lines lines up under its chain.
            Assert.Equal(Lines(
                "$total = @orders()",
                "  ->where('paid', true)",
                "  ->where('shipped', false)",
                "  ->sortBy('date')",
                "  ->map(fn(o) => {",
                "    return $o.total + $o.shipping_cost_for_the_order_and_the_tax_on_it",
                "  })",
                "  ->sum()"),
                Fmt(Lines(
                "$total = @orders()->where('paid', true)->where('shipped', false)->sortBy('date')->map(fn(o) => {",
                "  return $o.total + $o.shipping_cost_for_the_order_and_the_tax_on_it",
                "})->sum()")));
            string off = Lines("$total = @orders()->where('paid', true)->sortBy('date')->map(fn(o) => $o.total)->sum()");
            Assert.Equal(off, Fmt(off, Without(o => { o.WrapChains = false; o.WrapAttributes = false; o.WrapBodies = false; })));
        }

        [Fact]
        public void PutsEachStepOfALongPipeOnItsOwnLine()
        {
            Assert.Equal(Lines(
                "$names = $people",
                "  |> filter(fn(p) => $p.age > 18)",
                "  |> map(fn(p) => $p.name->upper())",
                "  |> sort()"),
                Fmt(Lines("$names = $people |> filter(fn(p) => $p.age > 18) |> map(fn(p) => $p.name->upper()) |> sort()")));
            // Never in a block's head: the { has to stay on its line.
            string head = Lines("if $people |> filter(fn(p) => $p.age > 18) |> map(fn(p) => $p.name) |> contains('Ada') {", "  echo 'yes'", "}");
            Assert.Equal(head, Fmt(head, Without(o => { o.WrapAttributes = false; o.WrapBodies = false; })));
        }

        [Fact]
        public void BreaksLongCommentsBetweenWords()
        {
            Assert.Equal(Lines(
                "// The app's cache. The store and time limit come from config/config.yaml, and",
                "// cache.ttl says how long.",
                "$x = 1"),
                Fmt(Lines("// The app's cache. The store and time limit come from config/config.yaml, and cache.ttl says how long.", "$x = 1")));
            // In a doc comment, a tag's or list item's text hangs under it, so it stays one paragraph.
            Assert.Equal(Lines(
                "  /// Loads the records for the dashboard, sorted by the date they were last",
                "  /// changed.",
                "  /// @param user The person who is signed in, whose permissions decide which",
                "  ///   records are shown.",
                "  /// - a list item that is long enough to need to be broken onto a second line",
                "  ///   here",
                "  fn dashboard(user) => @records($user)"),
                Fmt(Lines(
                "  /// Loads the records for the dashboard, sorted by the date they were last changed.",
                "  /// @param user The person who is signed in, whose permissions decide which records are shown.",
                "  /// - a list item that is long enough to need to be broken onto a second line here",
                "  fn dashboard(user) => @records($user)")).Replace("\n/// ", "\n  /// ").Replace("\nfn", "\n  fn").Insert(0, "  "));
        }

        [Fact]
        public void LeavesExamplesTablesAndLongWordsInComments()
        {
            string kept = Lines(
                "/// Sums a list.",
                "/// @example",
                "///   total = @sum([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20])",
                "/// | name | what it does, in a table row that runs a long way past the print width |",
                "/// ```",
                "/// x = @sum([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20])",
                "/// ```",
                "// see https://example.com/a/very/long/link/that/has/no/spaces/in/it/at/all/so/it/stays",
                "// kscript-fmt-ignore is not a reason to break a long line of comment text, either",
                "fn sum(xs) => $xs");
            Assert.Equal(kept, Fmt(kept));
            string comment = Lines("// " + string.Join(" ", Enumerable.Repeat("word", 30)), "$x = 1");
            Assert.Equal(comment, Fmt(comment, Without(o => o.WrapComments = false)));
        }

        [Fact]
        public void TheMeaningCheckReadsABrokenCommentAsTheSameComment()
        {
            Assert.True(CodeMeaning.Same(CodeParser.Parse("// one two three\n$x = 1\n"), CodeParser.Parse("// one two\n// three\n$x = 1\n"), out _));
            Assert.False(CodeMeaning.Same(CodeParser.Parse("// one two three\n$x = 1\n"), CodeParser.Parse("// one two\n// four\n$x = 1\n"), out string d));
            Assert.Equal("a comment changed at line 1", d);
        }

        // ---- every .kscript file in the repository ----------------------------------------------------------------

        [Fact]
        public void WrapsALongStringWithABackslashAtTheEndOfTheLine()
        {
            string input = Lines(
                "if true {",
                "  echo \"Hello { $name }, this line of text is long enough that it runs past the print width, so it wraps.\"",
                "}");
            Assert.Equal(Lines(
                "if true {",
                "  echo \"Hello { $name }, this line of text is long enough that it \\",
                "    runs past the print width, so it wraps.\"",
                "}"), Fmt(input, new FormatOptions { PrintWidth = 70 }));
        }

        [Fact]
        public void WrapsALongStringOverAsManyLinesAsItNeeds()
        {
            string words = string.Join(" ", Enumerable.Range(1, 40).Select(i => "word" + i));
            string result = Fmt(Lines("$x = '" + words + "' |> upper()"), new FormatOptions { PrintWidth = 60, WrapChains = false });
            string[] lines = result.TrimEnd('\n').Split('\n');
            Assert.True(lines.Length > 4);
            Assert.All(lines, l => Assert.True(l.Length <= 60, l));
            Assert.All(lines.Take(lines.Length - 1), l => Assert.EndsWith(" \\", l));
            Assert.All(lines.Skip(1), l => Assert.StartsWith("  word", l));
            Assert.EndsWith("' |> upper()", lines[^1]);
        }

        [Fact]
        public void LeavesStringsInsideBracketsAndStringsThatCannotFit()
        {
            FormatOptions narrow = new FormatOptions { PrintWidth = 40 };
            // Inside a call, the list wraps, not the string.
            string call = Lines("@f('a fairly long string that does not fit in forty columns')");
            Assert.Equal(call, Fmt(call, narrow));
            // A string that starts past the width can't be helped by a break.
            string late = Lines("Button(on_click: \"world = @new_world(1, 2, 3); playing = false\") \"Random soup\"");
            Assert.Equal(late, Fmt(late, narrow));
            // Text in { } is never split.
            string braces = Lines("echo \"{ $a + $b + $c + $d + $e + $f + $g + $h + $i + $j }\"");
            Assert.Equal(braces, Fmt(braces, narrow));
        }

        [Fact]
        public void WrapStringsCanBeTurnedOff()
        {
            string input = Lines("echo \"Hello, this line of text is long enough that it runs past the print width.\"");
            Assert.Equal(input, Fmt(input, new FormatOptions { PrintWidth = 40, WrapStrings = false }));
        }

        [Fact]
        public void ReindentsTheLinesAfterABackslash()
        {
            Assert.Equal(Lines(
                "if true {",
                "  echo \"one \\",
                "    two \\",
                "    three\"",
                "}"), Fmt(Lines(
                "if true {",
                "echo \"one \\",
                "           two \\",
                "three\"",
                "}")));
            // Without a backslash, the new line is part of the text, so the line is kept as it is.
            string kept = Lines("if true {", "  echo \"one", "           two\"", "}");
            Assert.Equal(kept, Fmt(kept));
        }

        [Fact]
        public void ABlockMovesWithItsStatementAndKeepsItsInsideIndentation()
        {
            Assert.Equal(Lines(
                "if true {",
                "  $q = ```sql",
                "    SELECT *",
                "      FROM t",
                "",
                "    WHERE a = '{ b }'",
                "    ```",
                "  echo $q",
                "}"), Fmt(Lines(
                "if true {",
                "$q = ```sql",
                "  SELECT *",
                "    FROM t",
                "",
                "  WHERE a = '{ b }'",
                "  ```",
                "echo $q",
                "}")));
            // Lines that can't move the whole way (tabs) leave the block as it is.
            string tabs = Lines("if true {", "$q = ```", "\tA", "```", "}");
            Assert.Equal(Lines("if true {", "  $q = ```", "\tA", "```", "}"), Fmt(tabs));
        }

        [Fact]
        public void TheInsideOfABlockIsNeverTouched()
        {
            string input = Lines(
                "Math(id: eq) ```latex",
                "  \\ln\\frac{k_2}{k_1}   =   \\frac{E}{R}   ",
                "      \\left(x\\right)",
                "  ```",
                "echo ```",
                "  a;b {   c   } // not a comment",
                "  ```");
            Assert.Equal(input.Replace("   \n", "\n"), Fmt(input).Replace("   \n", "\n"));
            Assert.Contains("\\frac{E}{R}   \n", Fmt(input));
        }

        public static IEnumerable<object[]> RepositoryFiles()
        {
            string root = FormatterTests.RepoRoot();
            foreach (string f in Directory.EnumerateFiles(root, "*.kscript", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                if (rel.Contains("/bin/") || rel.Contains("/obj/") || rel.Contains("node_modules") || rel.StartsWith(".git/")) continue;
                // CodeFormatTests.ConvertRoundTrips writes _rt_ copies beside the samples for a moment, from the other test project.
                if (Path.GetFileName(f).StartsWith("_rt_", StringComparison.Ordinal)) continue;
                // The sad-path scripts are wrong on purpose, and left out of kscript fmt.
                if (rel.Contains("/tests/mistakes/sad-path/", StringComparison.Ordinal)) continue;
                yield return new object[] { rel };
            }
        }

        [Theory]
        [MemberData(nameof(RepositoryFiles))]
        public void RepositoryFilesFormatSafelyAndStably(string relative)
        {
            string path = Path.Combine(FormatterTests.RepoRoot(), relative);
            string text = File.ReadAllText(path);
            FormatResult result = Formatter.Format(text, path);
            if (!result.Succeeded)
            {
                // `kscript make` templates hold {{ }} placeholders or a --- make header; anything else must format.
                Assert.True(text.Contains("{{", StringComparison.Ordinal) || text.StartsWith("--- make", StringComparison.Ordinal), relative + ": " + result.Error);
                return;
            }
            AssertSame(text, result.Text);
            Assert.Equal(result.Text, Formatter.Format(result.Text, path).Text);
        }
    }
}

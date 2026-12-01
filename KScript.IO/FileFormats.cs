using System.Text;

using KScript.Metadata;
using KScript.Runtime;

namespace KScript.IO
{
    internal static class FileFormats
    {
        internal static void Register(KScriptPackage.PackageBuilder p)
        {
            p.Command("read_bytes", "path: file_path", "Reads every byte of a file as a base64 value, including binary data.", "base64",
                c => Base64Type.EncodeBytes(KScript.Runtime.Dependencies.DependencyTrace.ReadBytes(IOPackage.PathOf(c.Need(0), c))));
            p.Command("write_bytes", "path: file_path, bytes: base64", "Writes the exact bytes held by a base64 value.", KType.Null, c =>
            {
                c.Host.CheckWrite("@write_bytes()");
                string path = IOPackage.PathOf(c.Need(0), c);
                if (!Base64Type.TryDecodeBytes(c.Need(1), out byte[] bytes)) throw c.Error("bytes must be a base64 value.", ErrorTypes.Type);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, bytes);
                return null;
            });
            p.Command("write_atomic", "path: file_path, value", "Replaces a file atomically with text or the bytes of a base64 value.", KType.Null, c =>
            {
                c.Host.CheckWrite("@write_atomic()");
                string path = IOPackage.PathOf(c.Need(0), c);
                object value = c.Need(1);
                if (!Base64Type.TryDecodeBytes(value, out byte[] bytes)) bytes = Encoding.UTF8.GetBytes(Values.ToStr(value));
                Atomic(path, bytes);
                return null;
            });
            p.Command("with_temp_file", "use: fn", "Calls a function with a temporary file, then removes the file when the call ends.", KType.Any,
                c => WithTemporary(c, file: true));
            p.Command("with_temp_folder", "use: fn", "Calls a function with a temporary folder, then removes it when the call ends.", KType.Any,
                c => WithTemporary(c, file: false));
            p.Command("read_csv", "path: file_path, header?: bool, as?: type", "Reads CSV as rows of maps (or rows of lists with header: false). An optional type validates the rows.", KType.List, ReadCsv);
            p.Command("write_csv", "path: file_path, rows: list, headers?: list", "Writes maps as CSV with a header, or lists as rows. Optional headers select and order columns.", KType.Null, WriteCsv);
            p.Examples(
                ("@read_bytes", "<do>@write_text('sample.txt', 'Hello')</do>\n<echo>{ @read_bytes('sample.txt') }</echo>"),
                ("@write_bytes", "<let name=\"data\" type=\"base64\" value=\"'AAE='\" />\n<do>@write_bytes('sample.bin', $data)</do>\n<echo>{ @read_bytes('sample.bin') }</echo>"),
                ("@write_atomic", "<do>@write_atomic('notes.txt', 'Saved')</do>\n<echo>{ @read_text('notes.txt') }</echo>"),
                ("@with_temp_file", "<echo>{ @with_temp_file(fn(file) => @exists($file)) }</echo>"),
                ("@with_temp_folder", "<echo>{ @with_temp_folder(fn(folder) => @exists($folder)) }</echo>"),
                ("@read_csv", "<do>@write_csv('people.csv', [{ name: 'Joan' }])</do>\n<echo>{ @read_csv('people.csv')->first().name }</echo>"),
                ("@write_csv", "<do>@write_csv('people.csv', [{ name: 'Joan' }])</do>\n<echo>{ @read_text('people.csv') }</echo>"));
        }

        private static void Atomic(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = Path.Combine(Path.GetDirectoryName(path), ".kscript-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                    stream.Write(bytes);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        private static object WithTemporary(CallContext call, bool file)
        {
            call.Host.CheckWrite($"@{call.Name}()");
            ICallable use = call.Fn(0);
            string folder = Path.Combine(call.Host.FileRoot ?? Path.GetTempPath(), "kscript-" + Guid.NewGuid().ToString("N"));
            call.Host.CheckPath(folder);
            Directory.CreateDirectory(folder);
            try
            {
                string path = file ? Path.Combine(folder, "file") : folder;
                if (file) File.Create(path).Dispose();
                return call.Call(use, new FileValue(path));
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            }
        }

        private static object ReadCsv(CallContext call)
        {
            string path = IOPackage.PathOf(call.Need(0), call);
            using var reader = new StreamReader(path);
            return Shapes.MapJson(call, Csv.Read(call, reader, call.Bool(1, true)), 2);
        }

        private static object WriteCsv(CallContext call)
        {
            call.Host.CheckWrite("@write_csv()");
            string path = IOPackage.PathOf(call.Need(0), call);
            string[] headers = call.Has(2) ? call.List(2).Select(Values.ToStr).ToArray() : null;
            Atomic(path, Encoding.UTF8.GetBytes(Csv.Write(call, call.List(1), headers)));
            return null;
        }
    }
}

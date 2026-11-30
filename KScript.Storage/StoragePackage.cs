using System.Text;

using KScript.Metadata;
using KScript.Runtime;

namespace KScript.Storage
{
    /// <summary>
    /// One of an app's folders (config, data, cache, state or logs), with methods to read and write the files in it:
    /// <c>@storage(config)->write_json('settings.json', $settings)</c>. Names are paths inside the folder; a name that
    /// would leave it (an absolute path, or ..) is refused.
    /// </summary>
    public sealed class StorageFolder : IKObject
    {
        public StorageFolder(string app, string kind, string path)
        {
            App = app;
            Kind = kind;
            Path = System.IO.Path.GetFullPath(path);
        }

        public string App { get; }
        public string Kind { get; }
        public string Path { get; }

        public string TypeName => KType.Storage;

        public string ToText() => Path;

        public override string ToString() => Path;

        public override bool Equals(object obj) => obj is StorageFolder f && f.Path == Path;

        public override int GetHashCode() => Path.GetHashCode();

        public bool TryGetMember(string name, out object value)
        {
            value = name switch
            {
                "path" => Path,
                "app" => App,
                "kind" => Kind,
                _ => null,
            };
            return value != null;
        }

        /// <summary>The full path of a name inside the folder. Throws when the name would leave it.</summary>
        public string Resolve(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new KScriptException("The file name is empty. Give a name inside the folder, such as 'settings.json'.", ErrorTypes.Argument);
            string relative = name.Trim().Replace('\\', '/');
            if (System.IO.Path.IsPathRooted(relative) || relative.Split('/').Contains(".."))
                throw new KScriptException($"'{name}' isn't inside the app's {Kind} folder. Use a name such as 'settings.json' or 'notes/today.txt'.", ErrorTypes.Permission);
            return System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, relative));
        }

        /// <summary>Methods go through the package, so their arguments are bound by name first (default:, ttl:, recursive).</summary>
        public bool TryCallMethod(CallContext call, string name, out object result)
        {
            result = null;
            return false;
        }

        /// <summary>Runs a method with its arguments already bound to their places.</summary>
        internal bool Invoke(CallContext call, string name, out object result)
        {
            result = name switch
            {
                "path_of" => Resolve(call.Str(0)),
                "exists" => call.Has(0) && call.Arg(0) != null ? Exists(Resolve(call.Str(0))) : Directory.Exists(Path),
                "read" => Read(call, File.ReadAllText),
                "read_json" => Read(call, path => Shapes.MapJson(call, Values.ParseJson(File.ReadAllText(path)), 2)),
                "read_bytes" => Read(call, path => Base64Type.EncodeBytes(File.ReadAllBytes(path))),
                "write_bytes" => WriteBytes(call),
                "file" => new KScript.IO.FileValue(Resolve(call.Str(0)), Path),
                "move" => Transfer(call, move: true),
                "copy" => Transfer(call, move: false),
                "write" => Write(call, call.Str(1), append: false),
                "append" => Write(call, call.Str(1), append: true),
                "write_json" => Write(call, Values.ToJson(call.Arg(1), indented: true), append: false),
                "delete" => Delete(call),
                "list" => List(call),
                "folder" => new StorageFolder(App, Kind, Resolve(call.Str(0))),
                "clear" => Clear(call),
                _ => NoMethod,
            };
            if (ReferenceEquals(result, NoMethod))
            {
                result = null;
                return false;
            }
            return true;
        }

        private static readonly object NoMethod = new object();

        private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

        /// <summary>A file's contents, or the default (null) when the file isn't there yet.</summary>
        private object Read(CallContext call, Func<string, object> read)
        {
            string path = Resolve(call.Str(0));
            return File.Exists(path) ? read(path) : call.Arg(1);
        }

        private object Write(CallContext call, string text, bool append)
        {
            call.Host.CheckWrite($"->{call.Name}()");
            string path = Resolve(call.Str(0));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            if (append)
            {
                // No encoding argument: naming UTF-8 here would start a new file with a byte order mark, which ->write() never does.
                File.AppendAllText(path, text);
                return null;
            }
            // Written beside the file and then moved over it, so a crash never leaves half a settings file.
            string temp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                File.WriteAllText(temp, text);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                File.Delete(temp);
            }
            return null;
        }

        private object WriteBytes(CallContext call)
        {
            call.Host.CheckWrite("->write_bytes()");
            if (!Base64Type.TryDecodeBytes(call.Need(1), out byte[] bytes)) throw call.Error("bytes must be a base64 value, such as an upload's .bytes or @read_bytes(path).", ErrorTypes.Type);
            string path = Resolve(call.Str(0));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            string temp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                File.Delete(temp);
            }
            return null;
        }

        /// <summary>Moves or copies a file (or folder) to another name in the folder; overwrite replaces what is there.</summary>
        private object Transfer(CallContext call, bool move)
        {
            call.Host.CheckWrite($"->{call.Name}()");
            string from = Resolve(call.Str(0)), to = Resolve(call.Str(1));
            bool isFolder = Directory.Exists(from);
            if (!isFolder && !File.Exists(from)) throw new KScriptException($"There is no '{call.Str(0)}' in the app's {Kind} folder.", ErrorTypes.FileNotFound);
            if (string.Equals(from, to, StringComparison.Ordinal)) return null;
            if (isFolder && to.StartsWith(from.TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new KScriptException($"'{call.Str(0)}' can't be {(move ? "moved" : "copied")} into itself.", ErrorTypes.Argument);
            bool overwrite = call.Bool(2);
            if (!overwrite && (File.Exists(to) || Directory.Exists(to)))
                throw new KScriptException($"'{call.Str(1)}' is already in the app's {Kind} folder. Add overwrite to replace it.", ErrorTypes.IO);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(to));
            if (!isFolder)
            {
                if (move) File.Move(from, to, overwrite);
                else File.Copy(from, to, overwrite);
                return null;
            }
            if (Directory.Exists(to)) Directory.Delete(to, recursive: true);
            else if (File.Exists(to)) File.Delete(to);
            if (move) Directory.Move(from, to);
            else CopyFolder(from, to);
            return null;
        }

        private static void CopyFolder(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string file in Directory.GetFiles(from)) File.Copy(file, System.IO.Path.Combine(to, System.IO.Path.GetFileName(file)), true);
            foreach (string dir in Directory.GetDirectories(from)) CopyFolder(dir, System.IO.Path.Combine(to, System.IO.Path.GetFileName(dir)));
        }

        private object Delete(CallContext call)
        {
            call.Host.CheckWrite("->delete()");
            string path = Resolve(call.Str(0));
            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }
            if (!Directory.Exists(path)) return false;
            Directory.Delete(path, recursive: true);
            return true;
        }

        private object List(CallContext call)
        {
            if (!Directory.Exists(Path)) return new List<object>();
            // A regex (/\.json$/) is matched against each name, folders included; text is a wildcard such as '*.json'.
            RegexValue regex = Values.Unwrap(call.Arg(0)) as RegexValue;
            string pattern = regex == null && call.Has(0) && call.Arg(0) != null ? call.Str(0) : "*";
            string[] parts = pattern.Replace('\\', '/').Split('/');
            if (System.IO.Path.IsPathRooted(pattern) || pattern.StartsWith('/') || pattern.StartsWith('\\') || parts.Contains(".."))
                throw new KScriptException($"'{pattern}' isn't inside the app's {Kind} folder. Use a pattern such as '*.json' or 'notes/*.txt'.", ErrorTypes.Permission);
            // A pattern may name a folder first (notes/*.txt); one that isn't there has no files.
            if (parts.Length > 1 && !Directory.Exists(System.IO.Path.Combine(Path, string.Join('/', parts[..^1])))) return new List<object>();
            var option = call.Bool(1) ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            return Directory.EnumerateFiles(Path, pattern, option)
                .Select(f => System.IO.Path.GetRelativePath(Path, f).Replace('\\', '/'))
                .Where(f => regex == null || RegexValue.Run(regex, r => r.IsMatch(f)))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .Cast<object>()
                .ToList();
        }

        private object Clear(CallContext call)
        {
            call.Host.CheckWrite("->clear()");
            if (!Directory.Exists(Path)) return 0d;
            int count = 0;
            foreach (string file in Directory.GetFiles(Path))
            {
                File.Delete(file);
                count++;
            }
            foreach (string dir in Directory.GetDirectories(Path))
            {
                count += Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length;
                Directory.Delete(dir, recursive: true);
            }
            return (double)count;
        }

        internal static readonly (string Name, string Type, string Description)[] Fields =
        {
            ("path", KType.String, "The folder's full path."),
            ("app", KType.String, "The app the folder belongs to."),
            ("kind", KType.String, "Which of the app's folders it is: config, data, cache, state or logs."),
        };

        internal static readonly (string Name, string Params, string Description, string Returns)[] Methods =
        {
            ("path_of", "name", "The full path of a file in the folder. The folder's own path is the field .path.", KType.String),
            ("exists", "name?", "True if the file (or, without a name, the folder) is there.", KType.Bool),
            ("read", "name, default?", "A file's text, or default (null) when it isn't there yet.", KType.String),
            ("read_json", "name, default?, as?: type", "Reads JSON and checks it against the optional as type, mapping a list item by item. A missing file returns default (null if omitted) as supplied.", KType.Any),
            ("read_bytes", "name, default?", "Every byte of a file as a base64 value, or default (null) when it isn't there yet.", "base64"),
            ("write_bytes", "name, bytes: base64", "Writes the exact bytes of a base64 value (an upload's .bytes, say) to a file, replacing it safely.", KType.Null),
            ("file", "name", "A file in the folder as a file value, with .size, .modified, .mime and the file methods.", KType.File),
            ("move", "from, to, overwrite?: bool", "Moves (or renames) a file or folder inside the folder. overwrite replaces what is at to.", KType.Null),
            ("copy", "from, to, overwrite?: bool", "Copies a file or folder inside the folder. overwrite replaces what is at to.", KType.Null),
            ("write", "name, text", "Writes text to a file, replacing it safely. Folders are created as needed.", KType.Null),
            ("append", "name, text", "Adds text to the end of a file.", KType.Null),
            ("write_json", "name, value", "Writes a value to a file as indented JSON, replacing it safely.", KType.Null),
            ("delete", "name", "Deletes a file, or a folder and everything in it. True if something was deleted.", KType.Bool),
            ("list", "pattern?, recursive?: bool", "The names of the files in the folder, such as ['notes/a.txt', 'settings.json']. pattern is a wildcard like '*.json', or a regex like /^notes\\/.*\\.md$/ matched against the whole name.", KType.List),
            ("folder", "name", "A folder inside this one, with the same methods.", KType.Storage),
            ("clear", "", "Deletes everything in the folder. Returns how many files were deleted.", KType.Number),
        };
    }

    /// <summary>
    /// KScript.Storage: the folders an app keeps its files in, in the right place on each platform, named after the app
    /// (app.name in kscript.json, else the script's name).
    /// </summary>
    public sealed class StoragePackage : KScriptPackage
    {
        public override string Name => "KScript.Storage";

        public override string Description => "App folders for config, data, cache, state and logs, in the right place on each platform.";

        /// <summary>The app's name for a call: the app argument, else the script's project or name.</summary>
        public static string AppName(CallContext c, int appArgument)
        {
            if (c.Has(appArgument) && c.Arg(appArgument) != null) return AppFolders.CleanName(c.Str(appArgument));
            return AppFolders.CleanName(AppFolders.AppNameFor(c.Module?.Directory ?? c.Host.WorkingDirectory, c.Module?.Path));
        }

        /// <summary>One of the app's folders.</summary>
        public static StorageFolder Folder(CallContext c, int kindArgument, int appArgument)
        {
            string kind = AppFolders.CheckKind(c.Has(kindArgument) && c.Arg(kindArgument) != null ? c.Str(kindArgument) : "data");
            string app = AppName(c, appArgument);
            return new StorageFolder(app, kind, AppFolders.Folder(app, kind));
        }

        protected override void Register(PackageBuilder p)
        {
            foreach (var f in StorageFolder.Fields)
                p.Field(KType.Storage, f.Name, f.Type, f.Description);
            foreach (var m in StorageFolder.Methods)
                p.Method(KType.Storage, m.Name, m.Params, m.Description, m.Returns, (t, c) => ((StorageFolder)t).Invoke(c, m.Name, out object r) ? r : null);

            p.Requires("KScript.IO");
            p.Command("storage", "kind?: config|data|cache|state|logs, app?",
                "One of the app's folders, in the right place for this platform: config (settings), data (the app's files), cache (files that can be made again), state (history, recent files) or logs. The default is data. The app is app.name in kscript.json, else the script's name.",
                KType.Storage, c => Folder(c, 0, 1),
                "<do>@storage(config)->write_json('settings.json', { theme: 'dark' })</do>\n<echo>{ @storage(config)->read_json('settings.json').theme }</echo>");
            p.Command("app_name", "", "The name the app's folders are named after: app.name in kscript.json, else name, else the script's name.", KType.String, c => AppName(c, 99),
                "<echo>{ @app_name() }</echo>");
            p.Command("app_folders", "app?", "Every folder of the app, by kind: { config: ..., data: ..., cache: ..., state: ..., logs: ... }.", KType.Map, c =>
            {
                string app = AppName(c, 0);
                var map = new Dictionary<string, object>();
                foreach (string kind in AppFolders.Kinds) map[kind] = AppFolders.Folder(app, kind);
                return map;
            }, "<echo>{ @app_folders(app: 'Notes').cache }</echo>");

            p.Examples(
                ("storage->path_of", "<echo>{ @storage(data)->path_of('notes/today.txt') }</echo>"),
                ("storage->exists", "<echo>{ @storage(config)->exists('settings.json') }</echo>"),
                ("storage->read", "<echo>{ @storage(data)->read('notes.txt', default: '') }</echo>"),
                ("storage->read_json", "<type name=\"Settings\" fields=\"theme: string\" />\n<let name=\"settings\" value=\"@storage(config)->read_json('settings.json', as: Settings)\" />\n<echo>{ $settings?.theme ?? 'light' }</echo>"),
                ("storage->write", "<do>@storage(data)->write('notes/today.txt', 'Buy milk')</do>"),
                ("storage->append", "<do>@storage(logs)->append('app.log', 'Started' + @char_of(10))</do>"),
                ("storage->write_json", "<do>@storage(config)->write_json('settings.json', { theme: 'dark', size: 14 })</do>"),
                ("storage->delete", "<do>@storage(cache)->delete('thumbnails')</do>"),
                ("storage->list", "<for each=\"name\" in=\"@storage(data)->list('*.txt', recursive)\"><echo>{ $name }</echo></for>"),
                ("storage->folder", "<let name=\"notes\" value=\"@storage(data)->folder('notes')\" />\n<do>$notes->write('today.txt', 'Buy milk')</do>"),
                ("storage->clear", "<echo>{ @storage(cache)->clear() } files removed</echo>"),
                ("storage->read_bytes", "<do>@storage(data)->write('logo.txt', 'hi')</do>\n<echo>{ @storage(data)->read_bytes('logo.txt') }</echo>"),
                ("storage->write_bytes", "<do>@storage(data)->write_bytes('avatars/1.bin', 'hi'->to_base64())</do>"),
                ("storage->file", "<do>@storage(data)->write('notes.txt', 'Buy milk')</do>\n<echo>{ @storage(data)->file('notes.txt').size } bytes</echo>"),
                ("storage->move", "<do>@storage(data)->write('draft.txt', 'hi'); @storage(data)->move('draft.txt', 'final.txt')</do>\n<echo>{ @storage(data)->exists('final.txt') }</echo>"),
                ("storage->copy", "<do>@storage(data)->write('a.txt', 'hi'); @storage(data)->copy('a.txt', 'b.txt', overwrite)</do>\n<echo>{ @storage(data)->read('b.txt') }</echo>"));
        }
    }
}

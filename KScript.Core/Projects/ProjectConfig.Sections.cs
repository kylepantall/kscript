using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KScript.Projects
{
    public sealed partial class ProjectConfig
    {
        private static void ReadAgents(JsonElement e, ProjectConfig config)
        {
            if (e.ValueKind != JsonValueKind.Object)
                throw new ProjectConfigException($"{config.FilePath}: agents should be an object with an optional merge list.");

            foreach (var p in e.EnumerateObject())
            {
                if (p.Name != "merge")
                {
                    config.Warnings.Add(SettingsSections.Agents.Unknown(p.Name));
                    continue;
                }
                if (p.Value.ValueKind != JsonValueKind.Array
                    || p.Value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString())))
                    throw new ProjectConfigException($"{config.FilePath}: agents.merge should be a list of Markdown file paths, such as [\"docs/project-guidance.md\"].");

                config.AgentMarkdown = p.Value.EnumerateArray().Select(item => item.GetString()).ToArray();
            }
        }

        private static void ReadPaths(JsonElement e, ProjectConfig config)
        {
            if (!Object(e, "paths", config)) return;
            foreach (var p in e.EnumerateObject())
            {
                if (!DefaultPaths.ContainsKey(p.Name))
                {
                    config.Warnings.Add($"paths: unknown folder '{p.Name}' (expected {string.Join(", ", DefaultPaths.Keys)}).");
                    continue;
                }
                string folder = String(p.Value, "paths." + p.Name, config);
                if (folder == null) continue;
                folder = folder.Replace('\\', '/').Trim().TrimEnd('/');
                if (folder.Length == 0) folder = ".";
                if (Path.IsPathRooted(folder) || folder.Split('/').Contains(".."))
                {
                    config.Warnings.Add($"paths.{p.Name} should be a folder inside the project, such as \"{DefaultPaths[p.Name]}\", not \"{folder}\".");
                    continue;
                }
                config.Paths[p.Name] = folder;
            }
            // @view() looks in paths.views unless http.views says otherwise.
            if (config.Paths.TryGetValue("views", out var views) && !config.httpViewsSet) config.Http.Views = views;
        }

        /// <summary>True once http.views is read, so paths.views doesn't replace it.</summary>
        private bool httpViewsSet;

        private static void ReadMake(JsonElement e, ProjectConfig config)
        {
            if (!Object(e, "make", config)) return;
            foreach (var p in e.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "syntax":
                        string format = String(p.Value, "make.syntax", config);
                        if (format == MakeSettings.KScriptFormat || format == MakeSettings.XmlFormat) config.Make.Format = format;
                        else if (format != null) config.Warnings.Add($"make.syntax should be \"kscript\" or \"xml\", not \"{format}\".");
                        break;
                    default:
                        RefuseRetired("make." + p.Name);
                        config.Warnings.Add(SettingsSections.Make.Unknown(p.Name));
                        break;
                }
            }
        }

        private static void ReadApp(JsonElement e, ProjectConfig config)
        {
            if (!Object(e, "app", config)) return;
            foreach (var p in e.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "main": config.App.Main = String(p.Value, "app.main", config); break;
                    case "main_function":
                        config.App.MainFunction = String(p.Value, "app.main_function", config);
                        if (config.App.MainFunction != null && !EntryScript.IsFunctionName(config.App.MainFunction))
                        {
                            config.Warnings.Add($"app.main_function should be a function's name, such as \"start\", not \"{config.App.MainFunction}\".");
                            config.App.MainFunction = null;
                        }
                        break;
                    case "name": config.App.Name = String(p.Value, "app.name", config); break;
                    case "id": config.App.Id = String(p.Value, "app.id", config); break;
                    case "version": config.App.Version = String(p.Value, "app.version", config); break;
                    case "icon": config.App.Icon = String(p.Value, "app.icon", config); break;
                    case "user_config": config.App.UserConfig = Bool(p.Value, "app.user_config", config) ?? false; break;
                    default:
                        config.Warnings.Add(SettingsSections.App.Unknown(p.Name));
                        break;
                }
            }
        }
    }
}

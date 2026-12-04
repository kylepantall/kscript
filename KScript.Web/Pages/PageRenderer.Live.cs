using KScript.Syntax.Text;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

using KScript.Runtime;
using KScript.Syntax.Markup;

namespace KScript.Pages
{
    public static partial class PageRenderer
    {
        /// <summary>
        /// A &lt;live&gt; block is re-rendered on the server when its handlers run in the browser.
        /// Its &lt;state&gt; travels with the page, signed, so the server keeps nothing between requests.
        /// </summary>
        private static void RenderLive(PageElement el, Scope scope, StringBuilder sb, RenderState state, string inferredId = null,
            IReadOnlySet<string> classFields = null)
        {
            if (state.InPlaceholder) throw new PageException("A live placeholder cannot contain another live block.");
            var ctx = state.Ctx;
            int depth = ctx.LiveParents.Count;
            if (depth > 0 && inferredId == null && !el.HasAttr("id")) throw new PageException("A nested live component needs an explicit ID.");
            string id = inferredId ?? (el.Attr("id") is string explicitId ? Interpolate(explicitId, scope, state, EscapeMode.None) : $"live-{++ctx.LiveCounter}");
            if (string.IsNullOrWhiteSpace(id) || ctx.LiveParents.Contains(id, StringComparer.Ordinal) || depth == 32)
                throw new PageException("Live components need distinct, nonempty IDs and no more than 32 parents.");
            if (ctx.LiveUnavailable?.Invoke() is string unavailable) throw new PageException(unavailable);
            string proof = ctx.RouteProof;
            bool fileComponent = proof == null && classFields?.Count > 0;
            string ownerProof = fileComponent ? "file-component\0" + ctx.SiteRoot + "\0" + ctx.EntryFile + "\0" +
                (ctx.Request.GetValueOrDefault("path") as string ?? "/" + Path.ChangeExtension(ctx.EntryFile, null)) : proof;
            string actionScope = ownerProof == null ? null : ownerProof + "\0" + state.File + "\0" + id +
                (depth == 0 ? string.Empty : "\0parents\0" + string.Join("\0", ctx.LiveParents));
            bool lazy = TemplateContract.IsRequired(el.HasAttr("lazy"), el.Attr("lazy"));
            bool defer = TemplateContract.IsRequired(el.HasAttr("defer"), el.Attr("defer"));
            if (lazy && defer) throw new PageException("A live block uses either lazy or defer.");
            string loadMode = proof == null ? null : lazy ? "visible" : defer ? "defer" : null;
            var boundFields = actionScope == null ? null : new Dictionary<string, object>();
            Dictionary<string, object> previouslyBound = null;
            var handlers = PageLive.Handlers(el);
            var liveScope = scope.Child();
            bool target = ctx.Live != null && ctx.Live.BlockId == id;
            bool expectedParents = ctx.Live != null && ctx.Live.Parents.Count >= depth &&
                ctx.LiveParents.SequenceEqual(ctx.Live.Parents.Take(depth).Select(parent => parent.Id), StringComparer.Ordinal);
            if (target && (!expectedParents || depth != ctx.Live.Parents.Count)) throw new LiveExpiredException();

            Dictionary<string, object> restored = target ? ctx.Live.State : null;
            if (!target && expectedParents && ctx.Live.Parents.Count > depth && ctx.Live.Parents[depth].Id == id)
            {
                if (actionScope == null) throw new LiveExpiredException();
                var parentState = PageLive.Verify(ctx.Live.Parents[depth].State, actionScope + "\0state");
                if (parentState.GetValueOrDefault("pending") is true) throw new LiveExpiredException();
                restored = (Dictionary<string, object>)parentState["values"];
            }

            if (target && actionScope != null)
            {
                var stateProof = fileComponent ? ctx.Live.State.GetValueOrDefault("component-proof") as string : ctx.Live.StateToken;
                var envelope = PageLive.Verify(stateProof, actionScope + "\0state");
                bool pending = envelope.GetValueOrDefault("pending") is true;
                if (pending != (ctx.Live.Handler == -2) || pending && loadMode == null) throw new LiveExpiredException();
                ctx.Live.State = (Dictionary<string, object>)envelope["values"];
                restored = ctx.Live.State;
                previouslyBound = (Dictionary<string, object>)envelope["binds"];
                if (ctx.Live.Binds.Keys.Any(k => !previouslyBound.ContainsKey(k))) throw new LiveExpiredException();
            }

            bool waiting = loadMode != null && !target && restored == null;
            if (classFields?.Count > 0)
                classFields = classFields.Except(el.Children.OfType<PageElement>().Where(c => c.Name == "state")
                    .Select(c => c.Attr("name")?.TrimStart('$'))).ToHashSet(StringComparer.Ordinal);
            Record instance = classFields?.Count > 0 && scope.TryGet("this", out var self) ? self as Record : null;
            Record initial = instance?.Copy();
            var (stateNames, queryNames, sessionNames, locked) = DeclareLiveState(el, liveScope, state, actionScope, restored, waiting, instance, classFields);

            if (target)
            {
                if (ctx.Live.Handler >= handlers.Count || ctx.Live.Handler < -2 ||
                    ctx.Live.Handler == -2 && actionScope == null) throw new LiveExpiredException();
                if (ctx.Live.Files != null && (actionScope == null || ctx.Live.Handler < 0)) throw new LiveExpiredException();
                if (actionScope != null && (ctx.Live.Handler >= 0 || ctx.Live.Binds.Count > 0))
                {
                    if (ctx.Live.Handler >= 0)
                    {
                        var argsProof = fileComponent ? ctx.Live.Args.GetValueOrDefault("component-proof") as string : ctx.Live.ArgsToken;
                        ctx.Live.Args = PageLive.Verify(argsProof, HandlerScope(actionScope, handlers[ctx.Live.Handler]));
                    }
                    CheckVisibleControls(el, id, state, liveScope, stateNames, actionScope, locked, instance, classFields);
                }
                foreach (var kv in ctx.Live.Binds)
                {
                    string[] path = kv.Key.Split('.');
                    if (!stateNames.Contains(path[0]) || locked.Contains(path[0]) ||
                        !TryBinding(liveScope, path, out object old, out var owner)) continue;
                    bool typed = classFields?.Contains(path[0]) == true;
                    // A form control sends text, a number, true/false, or a list of those (a multi-select, checkboxes).
                    // Untyped state takes nothing else from the browser, so a posted map can't replace a value.
                    static bool Plain(object v) => v is null or string or double or bool;
                    if (!typed && !Plain(kv.Value) && !(kv.Value is List<object> items && items.All(Plain)))
                        throw new PageResponseSignal(new PageResult
                        {
                            Status = 422, ContentType = "text/plain; charset=utf-8",
                            Body = $"The value sent for {kv.Key} isn't one a form control sends: text, a number, true or false, or a list of those.",
                        });
                    object next = !typed && kv.Value is string text && old is double && Values.TryNumber(text, out double number) ? number : kv.Value;
                    if (BindingOf(el, kv.Key) is { } binding)
                    {
                        // @bind($age, as: int, trim): read the value before it reaches the field.
                        (object converted, string problem) = BoundValues.Read(next, binding, kv.Key);
                        if (problem != null) throw new PageResponseSignal(new PageResult { Status = 422, ContentType = "text/plain; charset=utf-8", Body = problem });
                        next = converted;
                    }
                    try
                    {
                        if (owner == null) liveScope.Assign(path[0], next);
                        else
                        {
                            if (typed && owner is Record nested) nested.Set(ctx.Runtime.Interpreter, path[^1], next);
                            else owner[path[^1]] = next;
                            if (typed) liveScope.Assign(path[0], instance[path[0]]);
                        }
                    }
                    catch (KScriptException error) when (typed)
                    {
                        throw new PageResponseSignal(new PageResult { Status = 422, ContentType = "text/plain; charset=utf-8", Body = error.Message });
                    }
                }

                if (ctx.Live.Handler >= 0)
                {
                    var handlerScope = liveScope.Child();
                    foreach (var kv in ctx.Live.Args) handlerScope.Declare(kv.Key, kv.Value);
                    ctx.Live.Event["files"] = ctx.Live.Files ?? new Dictionary<string, object>();
                    handlerScope.Declare("event", ctx.Live.Event);
                    // reset: puts a <state> back to its value attribute, worked out again now.
                    var starts = el.Children.OfType<PageElement>().Where(c => c.Name == "state" && c.Attr("name") != null)
                        .ToDictionary(c => c.Attr("name").TrimStart('$'), c => c.Attr("value"), StringComparer.Ordinal);
                    handlerScope.Declare(HandlerShorthands.DefaultsVariable, new FieldDefault((string name, out object value) =>
                    {
                        value = null;
                        if (!starts.TryGetValue(name, out string expr)) return false;
                        value = string.IsNullOrWhiteSpace(expr) ? null : Eval(expr, liveScope, state);
                        return true;
                    }));
                    KScriptHost host = ctx.Runtime.Interpreter.Host;
                    bool previousCanWrite = host.CanWriteFiles;
                    ctx.InLiveAction = true;
                    host.CanWriteFiles = ctx.CanWriteLiveFiles;
                    try { ctx.Runtime.RunHandler(handlers[ctx.Live.Handler].Value ?? string.Empty, handlerScope, state.Module); }
                    finally
                    {
                        host.CanWriteFiles = previousCanWrite;
                        ctx.InLiveAction = false;
                    }
                    // A list or nested map can be changed in place inside an action without assigning its field.
                    if (instance != null)
                        foreach (string name in classFields)
                            if (instance[name] is List<object> or Dictionary<string, object> && !SameClassValue(initial[name], instance[name]))
                                liveScope.Assign(name, instance[name]);
                }
            }

            // render() ran before the state came back from the browser and before the action, so anything it worked
            // out from a field (.surface, $marks) is from the first state. Run it again with the fields as they are now.
            if (instance != null && state.RenderScope != null && classFields.Any(name => !SameClassValue(initial[name], instance[name])))
                RenderAgain(instance, state);

            var body = new StringBuilder();
            var inner = state.With(liveScope: liveScope);
            inner.ActionScope = actionScope;
            inner.Handlers = handlers;
            inner.BoundFields = boundFields;
            inner.VisibleActions = null;
            inner.UploadFields = null;
            inner.StreamTargets = null;
            inner.LockedFields = locked;
            bool skipRender = target && ctx.SkipLiveRender;
            if (skipRender) boundFields = previouslyBound;
            else RenderLiveChildren(el, id, liveScope, body, inner, waiting);

            var values = new Dictionary<string, object>();
            foreach (var name in stateNames)
            {
                liveScope.TryGet(name, out var v);
                // The route supplies fresh props on every request. Only persist class fields changed by an action.
                if (instance != null && classFields.Contains(name) && restored?.ContainsKey(name) != true &&
                    SameClassValue(initial[name], v)) continue;
                if (v is ICallable) throw new PageException($"State ${name} holds a lambda, which can't be sent to the browser.");
                values[name] = v;
            }
            string tag = el.Attr("as") ?? "div";
            var html = new StringBuilder();
            html.Append('<').Append(tag).Append(" data-ks-live=\"").Append(Values.HtmlEscape(id)).Append('"');
            string stateToken = actionScope == null ? PageLive.Sign(values) : PageLive.Sign(
                new Dictionary<string, object> { ["values"] = values, ["binds"] = boundFields, ["pending"] = waiting }, actionScope + "\0state");
            if (fileComponent) stateToken = FileLiveToken(stateToken);
            if (proof != null) html.Append(" data-ks-route=\"").Append(Values.HtmlEscape(proof)).Append('"');
            html.Append(" data-ks-state=\"").Append(Values.HtmlEscape(stateToken)).Append('"');
            if (waiting) html.Append(" data-ks-live-lazy=\"").Append(loadMode).Append('"');
            if (skipRender) html.Append(" data-ks-live-preserve");
            if (target && ctx.LiveEffects.Count > 0)
                html.Append(" data-ks-events=\"").Append(Values.HtmlEscape(Values.ToJson(ctx.LiveEffects))).Append('"');
            if (target && ctx.LiveRedirect != null)
                html.Append(" data-ks-redirect=\"").Append(Values.HtmlEscape(ctx.LiveRedirect)).Append('"');
            if (target && ctx.LiveDownload != null)
                html.Append(" data-ks-download=\"").Append(Values.HtmlEscape(Values.ToJson(ctx.LiveDownload))).Append('"');
            if (queryNames.Count > 0)
            {
                var parameters = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var entry in queryNames)
                {
                    object value = values[entry.Key];
                    if (value is not (null or string or double or bool))
                        throw new PageException($"State ${entry.Key} must be text, a number, a boolean or null to sync with the URL.");
                    parameters.Add(entry.Value, value);
                }
                html.Append(" data-ks-query=\"").Append(Values.HtmlEscape(Values.ToJson(parameters))).Append('"');
            }
            foreach (var a in el.Attributes.Where(a => a.Name is not ("id" or "as" or "lazy" or "defer")))
            {
                if (a.Value == null) html.Append(' ').Append(a.SourceName ?? a.Name);
                else html.Append(' ').Append(a.SourceName ?? a.Name).Append("=\"").Append(Interpolate(a.Value, scope, state, EscapeMode.Html).Replace("\"", "&quot;")).Append('"');
            }
            html.Append(" id=\"").Append(Values.HtmlEscape(id)).Append("\">");
            if (inferredId != null && state.Markdown) html.Append(PageMarkdown.ToHtml(body.ToString()));
            else html.Append(body);
            html.Append("</").Append(tag).Append('>');

            if (target)
            {
                foreach (var entry in sessionNames)
                    ctx.Runtime.SetSessionState(entry.Value, values[entry.Key]);
                ctx.Live.Output = html.ToString();
                var result = new PageResult { Body = html.ToString() };
                if (proof != null) result.Headers["X-KScript-Fragment"] = "1";
                throw new PageResponseSignal(result);
            }
            sb.Append(html);
        }

        /// <summary>Runs a script component's render() again and gives the template the new run's locals.</summary>
        private static void RenderAgain(Record instance, RenderState state)
        {
            var call = state.Module.Globals.Child();
            call.Declare("component", instance);
            var again = state.Ctx.Runtime.Evaluate("$component->render()", call, state.Module) as ComponentTemplate
                ?? throw new PageException($"{instance.Type.Name}->render() must return a Component.");
            state.RenderScope.TakeVariables(again.Scope);
        }

        private static (List<string> Names, Dictionary<string, string> Queries, Dictionary<string, string> Sessions, HashSet<string> Locked)
            DeclareLiveState(PageElement el, Scope liveScope, RenderState state, string actionScope,
                Dictionary<string, object> restored, bool waiting, Record instance, IReadOnlySet<string> classFields)
        {
            var ctx = state.Ctx;
            var stateNames = new List<string>();
            var queryNames = new Dictionary<string, string>(StringComparer.Ordinal);
            var sessionNames = new Dictionary<string, string>(StringComparer.Ordinal);
            var locked = new HashSet<string>(StringComparer.Ordinal);
            if (waiting) return (stateNames, queryNames, sessionNames, locked);
            if (instance != null)
            {
                foreach (string name in classFields)
                {
                    stateNames.Add(name);
                    liveScope.BindField(instance, name, ctx.Runtime.Interpreter);
                    if (restored?.TryGetValue(name, out object previous) != true) continue;
                    try { liveScope.Assign(name, previous); }
                    catch (KScriptException) { throw new LiveExpiredException(); }
                }
            }
            foreach (var st in el.Children.OfType<PageElement>().Where(c => c.Name == "state"))
            {
                string name = (st.Attr("name") ?? throw new PageException("<state> needs a name, e.g. <state name=\"count\" value=\"0\" />.")).TrimStart('$');
                stateNames.Add(name);
                if (TemplateContract.IsRequired(st.HasAttr("locked"), st.Attr("locked"))) locked.Add(name);
                string session = st.Attr("session");
                if (st.HasAttr("session"))
                {
                    if (string.IsNullOrWhiteSpace(session) || session.Length > 120 || sessionNames.ContainsValue(session) ||
                        !sessionNames.TryAdd(name, session))
                        throw new PageException("Session-backed live state needs a unique key of 1–120 characters.");
                    if (ctx.RouteProof == null)
                        throw new PageException("Session-backed live state needs a page served by KScript HTTP.");
                }
                string query = st.Attr("query");
                if (query != null && (query.Length == 0 || query.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_') ||
                    queryNames.ContainsValue(query) || !queryNames.TryAdd(name, query)))
                    throw new PageException("Each live state query parameter needs a unique name using letters, digits, hyphens or underscores.");
                if (restored?.TryGetValue(name, out var sent) == true)
                {
                    liveScope.Declare(name, sent);
                    continue;
                }
                string expr = st.Attr("value") ?? (st.Children.OfType<PageText>().Any() ? string.Concat(st.Children.OfType<PageText>().Select(t => t.Text)) : null);
                object initial = expr == null || expr.Trim().Length == 0 ? null : Eval(expr, liveScope, state);
                if (session != null && ctx.Runtime.TryGetSessionState(session, out object stored)) initial = stored;
                if (query != null && ctx.Request.GetValueOrDefault("query") is Dictionary<string, object> parameters &&
                    parameters.TryGetValue(query, out object parameter))
                {
                    string text = Values.ToStr(parameter);
                    initial = initial switch
                    {
                        double when Values.TryNumber(text, out double number) && double.IsFinite(number) => number,
                        bool when bool.TryParse(text, out bool boolean) => boolean,
                        null or string => text,
                        _ => initial,
                    };
                }
                liveScope.Declare(name, initial);
            }
            return (stateNames, queryNames, sessionNames, locked);
        }

        // An old screen may contain controls or loop rows the current user can no longer see. Render its
        // bindings against today's server data before accepting input. Each loop action signs its current
        // locals. The isolated copy keeps template assignments during this check out of the next render.
        private static void RenderLiveChildren(PageElement el, string id, Scope scope, StringBuilder output, RenderState state, bool waiting = false)
        {
            var parents = state.Ctx.LiveParents;
            var occurrences = state.Ctx.LiveComponentOccurrences;
            state.Ctx.LiveComponentOccurrences = new();
            parents.Add(id);
            try
            {
                var placeholder = el.Children.OfType<PageElement>().FirstOrDefault(child => child.Name == "placeholder");
                if (waiting)
                {
                    if (placeholder == null) return;
                    var preview = state.With();
                    preview.InPlaceholder = true;
                    RenderNodes(placeholder.Children, scope.Child(), output, preview);
                }
                else
                {
                    var children = placeholder == null ? el.Children :
                        el.Children.Where(child => child is not PageElement { Name: "placeholder" }).ToList();
                    RenderNodes(children, scope, output, state);
                }
            }
            finally
            {
                parents.RemoveAt(parents.Count - 1);
                state.Ctx.LiveComponentOccurrences = occurrences;
            }
        }

        private static void CheckVisibleControls(PageElement el, string id, RenderState state, Scope liveScope, List<string> stateNames, string actionScope,
            HashSet<string> lockedFields, Record instance, IReadOnlySet<string> classFields)
        {
            var probeScope = liveScope.Child();
            var values = new Dictionary<string, object>();
            foreach (string name in stateNames)
            {
                if (instance != null && classFields.Contains(name)) continue;
                liveScope.TryGet(name, out object value);
                values[name] = value;
            }
            foreach (var kv in (Dictionary<string, object>)Values.ParseJson(Values.ToJson(values))) probeScope.Declare(kv.Key, kv.Value);
            if (instance != null)
            {
                var copy = instance.Copy();
                probeScope.Declare("this", copy);
                foreach (string name in classFields) probeScope.BindField(copy, name, state.Ctx.Runtime.Interpreter);
            }
            var probe = state.With(liveScope: probeScope);
            probe.ActionScope = actionScope;
            probe.Handlers = PageLive.Handlers(el);
            probe.BoundFields = new Dictionary<string, object>();
            probe.VisibleActions = new HashSet<string>(StringComparer.Ordinal);
            probe.UploadFields = new HashSet<string>(StringComparer.Ordinal);
            probe.StreamTargets = new HashSet<string>(StringComparer.Ordinal);
            probe.LockedFields = lockedFields;
            RenderLiveChildren(el, id, probeScope, new StringBuilder(), probe);
            var ev = state.Ctx.Live;
            if ((ev.Handler >= 0 && !probe.VisibleActions.Contains(ev.ArgsToken)) || ev.Binds.Keys.Any(k => !probe.BoundFields.ContainsKey(k)) ||
                ev.Files?.Keys.Any(k => !probe.UploadFields.Contains(k)) == true)
                throw new LiveExpiredException();
            state.Ctx.LiveStreamTargets = probe.StreamTargets;
        }

        private static string HandlerScope(string blockScope, PageAttribute handler) =>
            blockScope + "\0action:" + handler.HandlerIndex + "\0" + handler.Name + "\0" + handler.Value;

        // The file server authenticates its request before resolving the page. Carry the class-component proof
        // inside that existing signed envelope, then verify it against the resolved component and visible controls.
        private static string FileLiveToken(string proof) =>
            PageLive.Sign(new Dictionary<string, object> { ["component-proof"] = proof });

        // Server props can contain cycles, callbacks or opaque secrets. Compare in memory so an unchanged
        // value never needs to be serialised or compared through user-facing operators.
        private static bool SameClassValue(object previous, object current, HashSet<(object, object)> visited = null)
        {
            if (ReferenceEquals(previous, current)) return true;
            if (previous is Dictionary<string, object> map && current is Dictionary<string, object> otherMap)
            {
                if (map.Count != otherMap.Count) return false;
                visited ??= new();
                return !visited.Add((previous, current)) || map.All(pair => otherMap.TryGetValue(pair.Key, out var value) &&
                    SameClassValue(pair.Value, value, visited));
            }
            if (previous is List<object> list && current is List<object> otherList)
            {
                if (list.Count != otherList.Count) return false;
                visited ??= new();
                return !visited.Add((previous, current)) || list.Zip(otherList).All(pair => SameClassValue(pair.First, pair.Second, visited));
            }
            return Equals(previous, current);
        }

        /// <summary>Variables declared between a handler's element and its live block, e.g. the loop item.</summary>
        private static Dictionary<string, object> LocalVariables(Scope scope, Scope liveScope)
        {
            var locals = new Dictionary<string, object>();
            for (var s = scope; s != null && s != liveScope; s = s.Parent)
            {
                foreach (var kv in s.OwnVariables)
                {
                    if (kv.Value is ICallable || locals.ContainsKey(kv.Key)) continue;
                    locals[kv.Key] = kv.Value;
                }
            }
            return locals;
        }
    }
}

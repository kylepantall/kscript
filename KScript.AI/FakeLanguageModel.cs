using KScript.Metadata;
using KScript.Runtime;

namespace KScript.AI
{
    /// <summary>
    /// @fake_llm(replies): from then on in the run, @llm, llm and $chat->ask() get their answers from here instead of
    /// Claude, and every prompt is kept, so a test can run code that asks a model without a key or the network.
    /// Replies are a list, used in order, or a function given each prompt. A map or list reply is the answer to a
    /// question with a schema.
    /// </summary>
    public sealed class FakeLanguageModel : ILanguageModel, IKObject
    {
        private readonly List<object> replies;
        private readonly ICallable reply;
        private readonly Interpreter interpreter;
        private readonly Scope scope;
        private readonly Module module;
        private readonly List<object> prompts = new List<object>();
        private int next;

        internal FakeLanguageModel(object replies, CallContext call)
        {
            switch (Values.Unwrap(replies))
            {
                case List<object> list:
                    this.replies = list;
                    break;
                case ICallable fn:
                    reply = fn;
                    break;
                default:
                    throw call.Error($"@fake_llm() needs replies: a list of answers, or a function such as fn(prompt) => 'Yes', but got {Values.Describe(replies)}.", ErrorTypes.Argument);
            }
            interpreter = call.Interpreter;
            scope = call.Scope;
            module = call.Module;
        }

        public string TypeName => KType.FakeLlm;

        public string ToText() => $"fake language model ({prompts.Count} prompts)";

        public AiReply Send(AiRequest request, CancellationToken cancellation)
        {
            string prompt = request.Messages.LastOrDefault(m => m.Role == "user" && m.Blocks.Any(b => b.Kind == AiBlockKind.Text))?.Text ?? string.Empty;
            prompts.Add(prompt);
            object answer;
            if (reply != null) answer = interpreter.Call(reply, new List<object> { prompt }, null, scope, module);
            else if (next < replies.Count) answer = replies[next++];
            else throw new KScriptException($"@fake_llm() was given {replies.Count} {(replies.Count == 1 ? "reply" : "replies")}, but the script asked a model {prompts.Count} times. The last prompt was: {prompt}", ErrorTypes.AI);
            string text = Values.Unwrap(answer) is Dictionary<string, object> or List<object> ? Values.ToJson(answer) : Values.ToStr(answer);
            return new AiReply { Blocks = new List<AiBlock> { AiBlock.FromText(text) }, StopReason = "end_turn" };
        }

        public bool TryGetMember(string name, out object value)
        {
            value = null;
            return false;
        }

        public bool TryCallMethod(CallContext call, string name, out object result)
        {
            switch (name)
            {
                case "prompts":
                    result = prompts.ToList();
                    return true;
                case "count":
                    if (call.Count > 0) throw new KScriptException("->count() takes no arguments.", ErrorTypes.Argument);
                    result = (double)prompts.Count;
                    return true;
            }
            result = null;
            return false;
        }
    }
}

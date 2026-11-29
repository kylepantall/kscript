using KScript.Language.Features;

namespace KScript.Language.Tests
{
    /// <summary>The editor knows the schedule file: Task inside Schedule, and a task's arguments.</summary>
    public class ScheduleEditorTests
    {
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "kscript-schedule-editor");

        private static readonly LanguageService Service = new LanguageService(files: new MemoryFiles());

        private const string Head = "import KScript.Queue\n\nfn tidy() {\n  echo 'tidied'\n}\n\n";

        private static List<string> Complete(string textWithCaret)
        {
            (string text, int offset) = TestHelpers.WithCaret(textWithCaret);
            return Service.GetCompletions(Service.Analyze(text, Path.Combine(Folder, "schedule.kscript")), offset).Select(i => i.Label).ToList();
        }

        [Fact]
        public void A_schedule_offers_tasks_and_their_arguments()
        {
            Assert.Contains("Task", Complete(Head + "Schedule {\n  ‸\n}"));
            List<string> arguments = Complete(Head + "Schedule {\n  Task(‸)\n}");
            foreach (string name in new[] { "cron", "every", "job", "run", "without_overlapping", "name" }) Assert.Contains(name, arguments);
        }

        [Fact]
        public void A_schedule_file_checks_clean()
        {
            string text = Head + "Schedule {\n  Task(every: 5m, run: @tidy, without_overlapping: true)\n  Task(cron: '0 3 * * *', run: @tidy, name: 'nightly')\n}\n";
            Assert.Empty(Service.Analyze(text, Path.Combine(Folder, "schedule.kscript")).Diagnostics);
        }
    }
}

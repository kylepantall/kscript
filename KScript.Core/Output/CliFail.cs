using System;
using System.IO;

using KScript.Runtime;

namespace KScript.Output
{
    /// <summary>
    /// How a kscript command stops on a problem, the same for every command: the message (or the error) on standard
    /// error, and the exit code that says which kind of problem it was (<see cref="ExitCodes"/>).
    /// </summary>
    public static class CliFail
    {
        /// <summary>The command line (or kscript.json) can't be run as written: exit code 2.</summary>
        public static int Usage(TextWriter error, string message)
        {
            new CliOutput(error).Error(message);
            return ExitCodes.Usage;
        }

        /// <summary>The settings or the command line are wrong, as the error says: exit code 2.</summary>
        public static int Usage(TextWriter error, Exception ex)
        {
            ErrorReport.Write(error, ex);
            return ExitCodes.Usage;
        }

        /// <summary>The command ran but couldn't finish its work: exit code 1.</summary>
        public static int Failed(TextWriter error, string message)
        {
            new CliOutput(error).Error(message);
            return ExitCodes.Failed;
        }

        /// <summary>The command ran but couldn't finish its work, as the error says: exit code 1.</summary>
        public static int Failed(TextWriter error, Exception ex)
        {
            ErrorReport.Write(error, ex);
            return ExitCodes.Failed;
        }

        /// <summary>An option the command doesn't have (see <see cref="CliReference.UnknownOption"/>): exit code 2.</summary>
        public static int UnknownOption(TextWriter error, string command, string option) =>
            Usage(error, CliReference.UnknownOption(command, option));
    }
}

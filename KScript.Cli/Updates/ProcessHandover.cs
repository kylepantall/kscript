using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace KScript.Updates
{
    /// <summary>
    /// Runs another kscript in this one's place, with the same arguments, working folder, environment (plus a few
    /// variables) and terminal. On Linux and macOS the process is replaced (execve), so the process id, signals,
    /// Ctrl+C and a container's PID 1 behave exactly as if the other kscript had been started directly. On Windows,
    /// or if that fails, the other kscript runs as a child: this one waits, forwards termination and its exit code,
    /// and the child never outlives it.
    /// </summary>
    internal static unsafe class ProcessHandover
    {
        public static int Run(string binary, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> variables)
        {
            Console.Out.Flush();
            Console.Error.Flush();
            // Returns only when the process could not be replaced.
            if (!OperatingSystem.IsWindows()) Exec(binary, args, variables);
            return RunChild(binary, args, variables);
        }

        /// <summary>The environment the other kscript gets: this one's (as kscript has changed it), with <paramref name="variables"/> set.</summary>
        internal static List<string> EnvironmentBlock(IReadOnlyDictionary<string, string> variables)
        {
            var all = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (DictionaryEntry e in System.Environment.GetEnvironmentVariables())
                if (e.Key is string key && e.Value is string value) all[key] = value;
            foreach (var v in variables) all[v.Key] = v.Value;
            return all.Select(kv => kv.Key + "=" + kv.Value).ToList();
        }

        /// <summary>Replaces this process with <paramref name="binary"/>. Returns only when that fails.</summary>
        internal static void Exec(string binary, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> variables)
        {
            IntPtr execve = Libc("execve");
            if (execve == IntPtr.Zero) return;
            var argv = new List<string> { binary };
            argv.AddRange(args);
            List<string> envp = EnvironmentBlock(variables);

            var allocated = new List<IntPtr>();
            IntPtr Utf8(string s)
            {
                IntPtr p = Marshal.StringToCoTaskMemUTF8(s);
                allocated.Add(p);
                return p;
            }
            try
            {
                IntPtr path = Utf8(binary);
                IntPtr[] argvp = argv.Select(Utf8).Append(IntPtr.Zero).ToArray();
                IntPtr[] envpp = envp.Select(Utf8).Append(IntPtr.Zero).ToArray();
                fixed (IntPtr* a = argvp)
                fixed (IntPtr* e = envpp)
                {
                    ((delegate* unmanaged<IntPtr, IntPtr*, IntPtr*, int>)execve)(path, a, e);
                }
            }
            finally
            {
                foreach (IntPtr p in allocated) Marshal.FreeCoTaskMem(p);
            }
        }

        /// <summary>A function of the C library this process already uses (execve, kill), or zero.</summary>
        internal static IntPtr Libc(string name)
        {
            if (NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), name, out IntPtr found)) return found;
            foreach (string library in new[] { "libc.so.6", "/usr/lib/libSystem.B.dylib", "libc" })
            {
                if (NativeLibrary.TryLoad(library, out IntPtr handle) && NativeLibrary.TryGetExport(handle, name, out found)) return found;
            }
            return IntPtr.Zero;
        }

        /// <summary>
        /// Runs <paramref name="binary"/> as a child in the same terminal and returns its exit code. Ctrl+C reaches both
        /// through the terminal (or console), so this one only waits; SIGTERM, SIGHUP and SIGQUIT sent to this one alone
        /// are passed on. On Windows the child is in a job that ends it if this process is ended.
        /// </summary>
        internal static int RunChild(string binary, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> variables)
        {
            var start = new ProcessStartInfo(binary) { UseShellExecute = false };
            foreach (string arg in args) start.ArgumentList.Add(arg);
            foreach (var v in variables) start.Environment[v.Key] = v.Value;

            ConsoleCancelEventHandler wait = (_, e) => e.Cancel = true;
            Console.CancelKeyPress += wait;
            var registrations = new List<PosixSignalRegistration>();
            try
            {
                using Process process = Process.Start(start);
                if (OperatingSystem.IsWindows()) WindowsJob.EndWithThisProcess(process);
                foreach (PosixSignal signal in new[] { PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGQUIT })
                {
                    registrations.Add(PosixSignalRegistration.Create(signal, context =>
                    {
                        context.Cancel = true;
                        // A Windows console sends its events to every process attached to it, the child included.
                        if (!OperatingSystem.IsWindows()) Forward(process.Id, context.Signal);
                    }));
                }
                process.WaitForExit();
                return process.ExitCode;
            }
            finally
            {
                foreach (PosixSignalRegistration r in registrations) r.Dispose();
                Console.CancelKeyPress -= wait;
            }
        }

        /// <summary>Sends <paramref name="signal"/> to process <paramref name="pid"/> (Linux and macOS). False when it can't.</summary>
        internal static bool Forward(int pid, PosixSignal signal)
        {
            if (OperatingSystem.IsWindows()) return false;
            int number = signal switch
            {
                PosixSignal.SIGHUP => 1,
                PosixSignal.SIGINT => 2,
                PosixSignal.SIGQUIT => 3,
                PosixSignal.SIGTERM => 15,
                _ => 0,
            };
            IntPtr kill = number == 0 ? IntPtr.Zero : Libc("kill");
            return kill != IntPtr.Zero && ((delegate* unmanaged<int, int, int>)kill)(pid, number) == 0;
        }
    }

    /// <summary>A Windows job object that ends the processes in it when the process that made it ends.</summary>
    internal static class WindowsJob
    {
        private const int ExtendedLimitInformation = 9;
        private const uint KillOnJobClose = 0x2000;

        /// <summary>The job's handle, kept open for the life of this process: Windows closes it, and ends the job, when this process ends.</summary>
        private static IntPtr job;

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimits
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            public BasicLimits Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateJobObjectW(IntPtr attributes, IntPtr name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, int length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int AssignProcessToJobObject(IntPtr job, IntPtr process);

        /// <summary>Puts <paramref name="process"/> in the job. Best effort: without it, the child still ends when its console does.</summary>
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        public static void EndWithThisProcess(Process process)
        {
            try
            {
                if (job == IntPtr.Zero)
                {
                    IntPtr made = CreateJobObjectW(IntPtr.Zero, IntPtr.Zero);
                    if (made == IntPtr.Zero) return;
                    var limits = new ExtendedLimits { Basic = new BasicLimits { LimitFlags = KillOnJobClose } };
                    if (SetInformationJobObject(made, ExtendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimits>()) == 0) return;
                    job = made;
                }
                AssignProcessToJobObject(job, process.Handle);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                // The child has already ended.
            }
        }
    }
}

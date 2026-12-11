using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Pagivault.Windows
{
    internal sealed class SandboxProcess : IDisposable
    {
        private const string ContainerName = "Pagivault.DocumentWorker.v1";
        private readonly SafeFileHandle job;
        private readonly SafeFileHandle process;
        private readonly string staging;
        internal readonly Stream Input;
        internal readonly Stream Output;

        internal static SandboxProcess Start()
        {
            IntPtr rawSid;
            int status = CreateAppContainerProfile(ContainerName, "Pagivault PDF worker",
                "Isolated local PDF processing", IntPtr.Zero, 0, out rawSid);
            if (status == unchecked((int)0x800700B7))
                status = DeriveAppContainerSidFromAppContainerName(ContainerName, out rawSid);
            if (status < 0) Marshal.ThrowExceptionForHR(status);
            string workPath = null;
            SafeFileHandle job = null, process = null;
            FileStream input = null, output = null;
            try
            {
                var sid = new SecurityIdentifier(rawSid);
                workPath = StageExecutable(sid);
                var executable = Path.Combine(workPath, "Worker.exe");
                using (var incoming = new Pipe())
                using (var outgoing = new Pipe())
                using (var errors = new Pipe())
                using (var attributes = new Attributes(2))
                {
                    incoming.KeepPrivate(incoming.Writer);
                    outgoing.KeepPrivate(outgoing.Reader);
                    errors.KeepPrivate(errors.Reader);
                    attributes.Capabilities(rawSid);
                    attributes.Handles(incoming.Reader, outgoing.Writer, errors.Writer);
                    var startup = new StartupInfoEx();
                    startup.Startup.Size = Marshal.SizeOf(typeof(StartupInfoEx));
                    startup.Startup.Flags = 0x100; // STARTF_USESTDHANDLES
                    startup.Startup.Input = incoming.Reader.DangerousGetHandle();
                    startup.Startup.Output = outgoing.Writer.DangerousGetHandle();
                    startup.Startup.Error = errors.Writer.DangerousGetHandle();
                    startup.Attributes = attributes.Pointer;
                    job = CreateLimits();
                    // Windows needs these profile keys in the explicit block to construct AppContainer redirections.
                    var environment = Marshal.StringToHGlobalUni(
                        "APPDATA=" + Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) + "\0" +
                        "LOCALAPPDATA=" + Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + "\0" +
                        "PATH=" + Environment.SystemDirectory + "\0" +
                        "SystemRoot=" + Directory.GetParent(Environment.SystemDirectory).FullName + "\0" +
                        "TEMP=" + Path.GetTempPath() + "\0TMP=" + Path.GetTempPath() + "\0" +
                        "USERPROFILE=" + Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\0\0");
                    try
                    {
                        ProcessInfo child;
                        const uint flags = 0x08000000 | 0x00080000 | 0x00000400 | 0x00000004;
                        if (!CreateProcess(executable, new StringBuilder("\"" + executable + "\" --document-worker"),
                            IntPtr.Zero, IntPtr.Zero, true, flags, environment, workPath, ref startup, out child))
                            throw Win32("Could not launch the AppContainer worker.");
                        process = new SafeFileHandle(child.Process, true);
                        using (var thread = new SafeFileHandle(child.Thread, true))
                        {
                            try
                            {
                                if (!AssignProcessToJobObject(job, process))
                                    throw Win32("Could not assign worker resource limits.");
                                if (ResumeThread(thread) == uint.MaxValue)
                                    throw Win32("Could not start the AppContainer worker.");
                            }
                            catch
                            {
                                TerminateProcess(process, 1);
                                throw;
                            }
                        }
                    }
                    finally { Marshal.FreeHGlobal(environment); }
                    // Keep only the parent ends. The child receives the handle allowlist above.
                    input = new FileStream(incoming.TakeWriter(), FileAccess.Write, 8192, false);
                    output = new FileStream(outgoing.TakeReader(), FileAccess.Read, 8192, false);
                    // Do not read worker diagnostics into the parent or log document contents.
                    return new SandboxProcess(job, process, workPath, input, output);
                }
            }
            catch
            {
                if (job != null) job.Dispose();
                if (process != null) process.Dispose();
                if (input != null) input.Dispose();
                if (output != null) output.Dispose();
                Clean(workPath);
                throw;
            }
            finally { FreeSid(rawSid); }
        }

        private SandboxProcess(SafeFileHandle job, SafeFileHandle process, string staging, Stream input, Stream output)
        {
            this.job = job;
            this.process = process;
            this.staging = staging;
            Input = input;
            Output = output;
        }

        internal void Abort() { TerminateJobObject(job, 1); }

        public void Dispose()
        {
            Abort();
            Input.Dispose();
            Output.Dispose();
            WaitForSingleObject(process, 3000);
            process.Dispose();
            job.Dispose();
            Clean(staging);
        }

        private static string StageExecutable(SecurityIdentifier sandbox)
        {
            var folder = Path.Combine(Path.GetTempPath(), "Pagivault-worker-" + Guid.NewGuid().ToString("N"));
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            using (var self = WindowsIdentity.GetCurrent())
                security.AddAccessRule(DirectoryRule(self.User, FileSystemRights.FullControl));
            security.AddAccessRule(DirectoryRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl));
            security.AddAccessRule(DirectoryRule(sandbox, FileSystemRights.ReadAndExecute));
            Directory.CreateDirectory(folder, security);
            try
            {
                File.Copy(Assembly.GetExecutingAssembly().Location, Path.Combine(folder, "Worker.exe"));
                return folder;
            }
            catch { Clean(folder); throw; }
        }

        private static FileSystemAccessRule DirectoryRule(SecurityIdentifier id, FileSystemRights access)
        {
            return new FileSystemAccessRule(id, access, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow);
        }

        private static void Clean(string folder)
        {
            if (folder == null) return;
            try
            {
                File.Delete(Path.Combine(folder, "Worker.exe"));
                Directory.Delete(folder);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static SafeFileHandle CreateLimits()
        {
            var job = CreateJobObject(IntPtr.Zero, null);
            if (job.IsInvalid) throw Win32("Could not create a document worker job.");
            var limits = new ExtendedLimits();
            limits.Basic.Flags = 0x2 | 0x8 | 0x100 | 0x400 | 0x2000;
            limits.Basic.ProcessTime = TimeSpan.FromSeconds(75).Ticks;
            limits.Basic.ActiveProcesses = 1;
            limits.ProcessMemoryLimit = new UIntPtr(768 * 1024 * 1024);
            if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf(typeof(ExtendedLimits))))
            {
                var failure = Win32("Could not set document worker limits.");
                job.Dispose();
                throw failure;
            }
            return job;
        }

        private static Win32Exception Win32(string message)
        {
            int error = Marshal.GetLastWin32Error();
            return new Win32Exception(error, message + " Windows error " + error + ".");
        }

        private sealed class Pipe : IDisposable
        {
            internal SafeFileHandle Reader;
            internal SafeFileHandle Writer;
            internal Pipe()
            {
                var security = new SecurityAttributes { Length = Marshal.SizeOf(typeof(SecurityAttributes)), Inherit = true };
                if (!CreatePipe(out Reader, out Writer, ref security, 0)) throw Win32("Could not open worker pipes.");
            }
            internal void KeepPrivate(SafeFileHandle handle)
            {
                if (!SetHandleInformation(handle, 1, 0)) throw Win32("Could not protect a worker pipe handle.");
            }
            internal SafeFileHandle TakeReader() { var handle = Reader; Reader = null; return handle; }
            internal SafeFileHandle TakeWriter() { var handle = Writer; Writer = null; return handle; }
            public void Dispose()
            {
                if (Reader != null) Reader.Dispose();
                if (Writer != null) Writer.Dispose();
            }
        }

        private sealed class Attributes : IDisposable
        {
            internal readonly IntPtr Pointer;
            private IntPtr capabilities, handles;
            internal Attributes(int count)
            {
                IntPtr size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, count, 0, ref size);
                if (size == IntPtr.Zero) throw Win32("Could not size worker process attributes.");
                Pointer = Marshal.AllocHGlobal(size);
                if (!InitializeProcThreadAttributeList(Pointer, count, 0, ref size))
                {
                    var failure = Win32("Could not initialize worker process attributes.");
                    Marshal.FreeHGlobal(Pointer);
                    throw failure;
                }
            }
            internal void Capabilities(IntPtr sid)
            {
                var value = new SecurityCapabilities { Sid = sid };
                int size = Marshal.SizeOf(typeof(SecurityCapabilities));
                capabilities = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(value, capabilities, false);
                Update(new IntPtr(0x00020009), capabilities, size);
            }
            internal void Handles(params SafeFileHandle[] values)
            {
                int size = IntPtr.Size * values.Length;
                handles = Marshal.AllocHGlobal(size);
                for (int i = 0; i < values.Length; i++)
                    Marshal.WriteIntPtr(handles, i * IntPtr.Size, values[i].DangerousGetHandle());
                Update(new IntPtr(0x00020002), handles, size);
            }
            private void Update(IntPtr key, IntPtr value, int size)
            {
                if (!UpdateProcThreadAttribute(Pointer, 0, key, value, new UIntPtr((uint)size), IntPtr.Zero, IntPtr.Zero))
                    throw Win32("Could not enforce worker process attributes.");
            }
            public void Dispose()
            {
                DeleteProcThreadAttributeList(Pointer);
                Marshal.FreeHGlobal(Pointer);
                Marshal.FreeHGlobal(capabilities);
                Marshal.FreeHGlobal(handles);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityCapabilities { internal IntPtr Sid, Capabilities; internal uint Count, Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes { internal int Length; internal IntPtr Descriptor; [MarshalAs(UnmanagedType.Bool)] internal bool Inherit; }
        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo
        {
            internal int Size;
            internal IntPtr Reserved, Desktop, Title;
            internal uint X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
            internal ushort Show, ReservedCount;
            internal IntPtr ReservedData, Input, Output, Error;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfoEx { internal StartupInfo Startup; internal IntPtr Attributes; }
        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo { internal IntPtr Process, Thread; internal uint ProcessId, ThreadId; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimits
        {
            internal long ProcessTime, JobTime;
            internal uint Flags;
            internal UIntPtr MinimumSet, MaximumSet;
            internal uint ActiveProcesses;
            internal UIntPtr Affinity;
            internal uint Priority, Scheduling;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters { internal ulong Read, Write, Other, ReadBytes, WrittenBytes, OtherBytes; }
        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            internal BasicLimits Basic;
            internal IoCounters Io;
            internal UIntPtr ProcessMemoryLimit, JobMemoryLimit, ProcessPeak, JobPeak;
        }

        [DllImport("userenv.dll", CharSet = CharSet.Unicode)] private static extern int DeriveAppContainerSidFromAppContainerName(string name, out IntPtr sid);
        [DllImport("userenv.dll", CharSet = CharSet.Unicode)] private static extern int CreateAppContainerProfile(string name, string title, string description, IntPtr capabilities, uint count, out IntPtr sid);
        [DllImport("advapi32.dll")] private static extern IntPtr FreeSid(IntPtr sid);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CreatePipe(out SafeFileHandle reader, out SafeFileHandle writer, ref SecurityAttributes attributes, uint size);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetHandleInformation(SafeFileHandle handle, uint mask, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool InitializeProcThreadAttributeList(IntPtr attributes, int count, uint flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool UpdateProcThreadAttribute(IntPtr attributes, uint flags, IntPtr attribute, IntPtr value, UIntPtr size, IntPtr previous, IntPtr previousSize);
        [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr attributes);
        [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcess(string executable, StringBuilder commandLine, IntPtr processRights, IntPtr threadRights,
            bool inherit, uint flags, IntPtr environment, string workDirectory, ref StartupInfoEx startup, out ProcessInfo child);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref ExtendedLimits limits, uint size);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeFileHandle process);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(SafeFileHandle thread);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(SafeFileHandle process, uint code);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateJobObject(SafeFileHandle job, uint code);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace DevProxyApp
{
    public class JobObjectManager : IDisposable

    {

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]

        static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]

        static extern bool SetInformationJobObject(IntPtr hJob, int JobObjectInformationClass, IntPtr lpJobObjectInformation, uint cbJobObjectInformationLength);

        [DllImport("kernel32.dll", SetLastError = true)]

        static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]

        static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]

        static extern bool TerminateJobObject(IntPtr hJob, uint exitCode);

        const int JobObjectExtendedLimitInformation = 9;

        const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

        [StructLayout(LayoutKind.Sequential)]

        struct IO_COUNTERS

        {

            public ulong ReadOperationCount;

            public ulong WriteOperationCount;

            public ulong OtherOperationCount;

            public ulong ReadTransferCount;

            public ulong WriteTransferCount;

            public ulong OtherTransferCount;

        }

        [StructLayout(LayoutKind.Sequential)]

        struct JOBOBJECT_BASIC_LIMIT_INFORMATION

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

        struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION

        {

            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;

            public IO_COUNTERS IoInfo;

            public UIntPtr ProcessMemoryLimit;

            public UIntPtr JobMemoryLimit;

            public UIntPtr PeakProcessMemoryLimit;

            public UIntPtr PeakJobMemoryLimit;

        }

        IntPtr handle;

        public JobObjectManager(bool killOnClose = true)

        {

            handle = CreateJobObject(IntPtr.Zero, null);

            if (handle != IntPtr.Zero)

            {

                JOBOBJECT_EXTENDED_LIMIT_INFORMATION info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();

                info.BasicLimitInformation.LimitFlags = killOnClose ? JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE : 0;

                int length = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));

                IntPtr pInfo = Marshal.AllocHGlobal(length);

                try

                {

                    Marshal.StructureToPtr(info, pInfo, false);

                    SetInformationJobObject(handle, JobObjectExtendedLimitInformation, pInfo, (uint)length);

                }

                finally

                {

                    Marshal.FreeHGlobal(pInfo);

                }

            }

        }

        public bool AssignProcess(IntPtr hProcess)

        {

            if (handle == IntPtr.Zero) return false;

            return AssignProcessToJobObject(handle, hProcess);

        }

        public void Terminate() { if(handle!=IntPtr.Zero && !TerminateJobObject(handle,1)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()); }

        [DllImport("kernel32.dll", SetLastError = true)]

        static extern bool QueryInformationJobObject(IntPtr job, int infoClass, IntPtr buffer, uint length, out uint returned);

        public int[] ProcessIds() {

            if(handle==IntPtr.Zero)return new int[0];

            int size=4096;

            for(int attempt=0;attempt<4;attempt++,size*=2) {

                IntPtr buffer=Marshal.AllocHGlobal(size);

                try {

                    uint returned;

                    if(QueryInformationJobObject(handle,3,buffer,(uint)size,out returned)) {

                        int count=Marshal.ReadInt32(buffer,4);

                        if(count<0 || count>(size-8)/IntPtr.Size)throw new InvalidDataException("Invalid job process list.");

                        var ids=new int[count];

                        for(int i=0;i<count;i++)ids[i]=checked((int)Marshal.ReadIntPtr(buffer,8+i*IntPtr.Size).ToInt64());

                        return ids;

                    }

                    if(Marshal.GetLastWin32Error()!=234) return new int[0];

                } finally {Marshal.FreeHGlobal(buffer);}

            }

            return new int[0];

        }

        public void Dispose()

        {

            if (handle != IntPtr.Zero)

            {

                CloseHandle(handle);

                handle = IntPtr.Zero;

            }

        }

    }
}

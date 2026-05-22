using JinnDev.Utilities.Monad;
using System.Runtime.InteropServices;

namespace JinnDev.JCMU.Addon.WTFCleanup.Services;

internal static class RestartManagerInterop
{
    private const int RmErrorSuccess = 0;
    private const int RmErrorMoreData = 234;
    private const int CchRmMaxAppName = 255;
    private const int CchRmMaxSvcName = 63;

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxAppName + 1)]
        public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxSvcName + 1)]
        public string strServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint pSessionHandle);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFilenames,
        uint nApplications, [In] RM_UNIQUE_PROCESS[]? rgApplications, uint nServices, string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded,
        ref uint pnProcInfo, [In, Out] RM_PROCESS_INFO[] rgAffectedApps, out uint lpdwRebootReasons);

    /// <summary>
    /// Queries the Windows Restart Manager for all Process IDs currently holding a lock on the specified file.
    /// </summary>
    public static Maybe<List<int>> GetLockingProcessIds(string filePath)
    {
        return Maybe.Try<List<int>>(() =>
        {
            var pids = new List<int>();
            string key = Guid.NewGuid().ToString();

            int res = RmStartSession(out uint handle, 0, key);
            if (res != RmErrorSuccess)
                return pids; // Silently fail to empty list, let fallback logic handle it.

            try
            {
                string[] resources = [filePath];
                res = RmRegisterResources(handle, (uint)resources.Length, resources, 0, null, 0, null);
                if (res != RmErrorSuccess)
                    return pids;

                uint arrayNeeded = 0;
                uint arrayCount = 0;
                RM_PROCESS_INFO[]? arrayInfo = null;

                // Loop to handle concurrency if a new process locks the file between length query and data query
                res = RmGetList(handle, out arrayNeeded, ref arrayCount, arrayInfo!, out uint rebootReasons);
                if (res == RmErrorMoreData)
                {
                    arrayInfo = new RM_PROCESS_INFO[arrayNeeded];
                    arrayCount = arrayNeeded;
                    res = RmGetList(handle, out arrayNeeded, ref arrayCount, arrayInfo, out rebootReasons);
                }

                if (res == RmErrorSuccess && arrayInfo != null)
                {
                    for (int i = 0; i < arrayCount; i++)
                    {
                        pids.Add(arrayInfo[i].Process.dwProcessId);
                    }
                }

                return pids;
            }
            finally
            {
                // CRITICAL: Prevent unmanaged handle leak in the JCMU host process
                RmEndSession(handle);
            }
        });
    }
}
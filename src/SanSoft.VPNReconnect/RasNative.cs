using System.Runtime.InteropServices;
using System.Text;

namespace SanSoft.VPNReconnect;

/// <summary>
/// Verbindungsaufbau über die RAS-API (rasapi32.dll).
///
/// rasdial.exe kann die von Windows gespeicherten EAP-Anmeldedaten (z. B. IKEv2 mit EAP-MSCHAPv2)
/// nicht verwenden und bricht mit Fehler 703 ab. Die Taskleiste/Windows-Einstellungen holen sich diese
/// Daten selbst; hier geschieht dasselbe: RasGetEntryDialParams + RasGetEapUserData -> RasDial.
/// </summary>
internal static class RasNative
{
    private const int ERROR_BUFFER_TOO_SMALL = 603;

    public static RasdialResult Dial(VpnEntry entry)
    {
        var dialParams = new RASDIALPARAMS { dwSize = Marshal.SizeOf<RASDIALPARAMS>(), szEntryName = entry.Name };
        int rc = RasGetEntryDialParams(entry.PhonebookPath, ref dialParams, out _);
        if (rc != 0) return new RasdialResult(rc, "Gespeicherte Verbindungsdaten nicht lesbar: " + ErrorText(rc));

        IntPtr eapData = IntPtr.Zero;
        try
        {
            int eapSize = 0;
            rc = RasGetEapUserData(IntPtr.Zero, entry.PhonebookPath, entry.Name, IntPtr.Zero, ref eapSize);
            if (rc == ERROR_BUFFER_TOO_SMALL && eapSize > 0)
            {
                eapData = Marshal.AllocHGlobal(eapSize);
                rc = RasGetEapUserData(IntPtr.Zero, entry.PhonebookPath, entry.Name, eapData, ref eapSize);
                if (rc != 0) eapSize = 0;
            }
            else
            {
                eapSize = 0; // kein EAP bzw. keine gespeicherten EAP-Daten -> ohne EAP-Info wählen
            }

            var extensions = new RASDIALEXTENSIONS
            {
                dwSize = Marshal.SizeOf<RASDIALEXTENSIONS>(),
                RasEapInfo = new RASEAPINFO { dwSizeofEapInfo = eapSize, pbEapInfo = eapSize > 0 ? eapData : IntPtr.Zero },
            };

            IntPtr handle = IntPtr.Zero;
            rc = RasDial(ref extensions, entry.PhonebookPath, ref dialParams, 0, IntPtr.Zero, ref handle);
            if (rc != 0)
            {
                if (handle != IntPtr.Zero) RasHangUp(handle);
                return new RasdialResult(rc, ErrorText(rc));
            }
            return new RasdialResult(0, eapSize > 0 ? "Verbunden (gespeicherte EAP-Anmeldedaten)." : "Verbunden.");
        }
        finally
        {
            if (eapData != IntPtr.Zero) Marshal.FreeHGlobal(eapData);
        }
    }

    public static string ErrorText(int code)
    {
        var sb = new StringBuilder(512);
        return RasGetErrorString(code, sb, sb.Capacity) == 0 ? sb.ToString().Trim() : $"RAS-Fehler {code}";
    }

    // ras.h definiert alle Strukturen mit #pragma pack(4)

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    private struct RASDIALPARAMS
    {
        public int dwSize;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string szEntryName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 129)] public string szPhoneNumber;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 129)] public string szCallbackNumber;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string szUserName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string szPassword;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)] public string szDomain;
        public int dwSubEntry;
        public IntPtr dwCallbackId;
        public int dwIfIndex;
        public IntPtr szEncPassword;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct RASEAPINFO
    {
        public int dwSizeofEapInfo;
        public IntPtr pbEapInfo;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct RASDEVSPECIFICINFO
    {
        public int dwSize;
        public IntPtr pbDevSpecificInfo;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct RASDIALEXTENSIONS
    {
        public int dwSize;
        public int dwfOptions;
        public IntPtr hwndParent;
        public IntPtr reserved;
        public IntPtr reserved1;
        public RASEAPINFO RasEapInfo;
        public int fSkipPppAuth;
        public RASDEVSPECIFICINFO RasDevSpecificInfo;
    }

    [DllImport("rasapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RasGetEntryDialParams(string lpszPhonebook, ref RASDIALPARAMS lpRasDialParams, out bool lpfPassword);

    [DllImport("rasapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RasGetEapUserData(IntPtr hToken, string pszPhonebook, string pszEntry, IntPtr pbEapData, ref int pdwSizeofEapData);

    [DllImport("rasapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RasDial(ref RASDIALEXTENSIONS lpRasDialExtensions, string lpszPhonebook,
        ref RASDIALPARAMS lpRasDialParams, int dwNotifierType, IntPtr lpvNotifier, ref IntPtr lphRasConn);

    [DllImport("rasapi32.dll")]
    private static extern int RasHangUp(IntPtr hRasConn);

    [DllImport("rasapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RasGetErrorString(int uErrorValue, StringBuilder lpszErrorString, int cBufSize);
}

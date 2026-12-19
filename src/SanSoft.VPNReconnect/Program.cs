using System.Text;

namespace SanSoft.VPNReconnect;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, @"Local\SanSoft.VPNReconnect", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "SanSoft VPN-Reconnect läuft bereits (siehe Infobereich der Taskleiste).",
                AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        // rasdial gibt seine Meldungen in der OEM-Codepage aus (z. B. 850)
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        ApplicationConfiguration.Initialize();
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        Application.Run(new TrayApplicationContext());
    }
}

internal static class AppInfo
{
    public const string Name = "SanSoft VPN-Reconnect";
}

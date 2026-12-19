namespace SanSoft.VPNReconnect.UI;

/// <summary>
/// Programm-Icon (app.ico, alle Größen von 16 bis 256 px) für Fenster und Taskleiste.
/// Dieselbe Datei ist per ApplicationIcon auch als Icon der EXE eingebunden.
/// </summary>
internal static class AppIcon
{
    private static Icon? _icon;

    public static Icon Get()
    {
        if (_icon != null) return _icon;
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("SanSoft.VPNReconnect.app.ico");
        _icon = stream != null
            ? new Icon(stream)
            : Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
        return _icon;
    }
}

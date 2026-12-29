using System.Drawing;

namespace DriftLight.Services;

public static class TrayIconFactory
{
    public static Icon CreateAppIcon()
    {
        if (!string.IsNullOrEmpty(Environment.ProcessPath))
        {
            try
            {
                var associated = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
                if (associated is not null) return associated;
            }
            catch { }
        }

        try
        {
            var info = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/app.ico", UriKind.Absolute));
            if (info?.Stream is not null)
            {
                using var stream = info.Stream;
                return new Icon(stream);
            }
        }
        catch { }

        return (Icon)SystemIcons.Application.Clone();
    }
}

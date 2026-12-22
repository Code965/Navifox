using Navifox.App.Services;
using Tmds.DBus.Protocol;
using Xunit;

namespace Navifox.AppTests;

public sealed class CrashReporterTests
{
    [Fact]
    public void UnServizioDelDesktopMancanteNonEUnErroreDaSegnalare()
    {
        var missing = new DBusException("org.freedesktop.DBus.Error.ServiceUnknown", "The name com.canonical.AppMenu.Registrar was not provided by any .service files");
        Assert.True(CrashReporter.IsMissingDesktopService(new AggregateException(missing)));
        Assert.False(CrashReporter.IsMissingDesktopService(new AggregateException(missing, new InvalidOperationException("vero errore"))));
        Assert.False(CrashReporter.IsMissingDesktopService(new DBusException("org.freedesktop.DBus.Error.AccessDenied", "no")));
        Assert.False(CrashReporter.IsMissingDesktopService(new InvalidOperationException("org.freedesktop.DBus.Error.ServiceUnknown")));
    }
}

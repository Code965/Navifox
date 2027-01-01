using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Navifox.App.ViewModels;
using Navifox.App.Views;
using Navifox.Core.Models;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(Navifox.AppUITests.GridTestApp))]

namespace Navifox.AppUITests;

public static class GridTestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<GridTestApplication>()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public sealed class GridTestApplication : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://Navifox.AppUITests/"))
            { Source = new Uri("avares://Avalonia.Controls.DataGrid/Themes/Fluent.xaml") });
        Styles.Add(new StyleInclude(new Uri("avares://Navifox.AppUITests/"))
            { Source = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml") });
    }
}

public sealed class ObjectsGridLayoutTests
{
    private static TreeNodeViewModel Category(string database) => new("Tabelle", "table", TreeNodeKind.Category,
        new ConnectionProfile { Name = "Layout test" }, database, database, "Tabelle");

    [AvaloniaFact]
    public void CambiareContestoPrimaDelPrimoLayoutNonGeneraLarghezzeInfinite()
    {
        var model = new ObjectsTabViewModel(_ => Task.CompletedTask, () => Task.CompletedTask);
        var view = new ObjectsView { DataContext = model };
        model.Show(Category("primo"), []);
        model.Clear();
        Dispatcher.UIThread.RunJobs();
        var grid = view.FindControl<DataGrid>("ObjectsGrid")!;
        Assert.All(grid.Columns, column => Assert.True(double.IsFinite(column.Width.Value)));
    }

    [AvaloniaTheory]
    [InlineData(480)]
    [InlineData(1400)]
    public void TornareAllaHomeERiaprireGliOggettiRicalibraLaGriglia(double width)
    {
        var model = new ObjectsTabViewModel(_ => Task.CompletedTask, () => Task.CompletedTask);
        var view = new ObjectsView { DataContext = model };
        var window = new Window { Content = view, Width = width, Height = 600 };
        try
        {
            window.Show();
            for (var i = 0; i < 3; i++)
            {
                model.Show(Category("database" + i), [new ObjectRowViewModel(new DatabaseObjectInfo(new string('t', 80), "TABLE", Comment: new string('c', 200)))]);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                model.Clear();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
            }
            model.Show(Category("ultimo"), [new ObjectRowViewModel(new DatabaseObjectInfo("tabella", "TABLE"))]);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var grid = view.FindControl<DataGrid>("ObjectsGrid")!;
            Assert.All(grid.Columns.Where(column => column.IsVisible), column => Assert.True(double.IsFinite(column.ActualWidth)));
        }
        finally { window.Close(); }
    }
}

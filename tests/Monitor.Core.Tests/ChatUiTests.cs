using System.Xml.Linq;

namespace PcHeatMonitor.Tests;

/// <summary>
/// Task 13 bug: the chat opened by itself and ✕ didn't close it. The element that showed it bound its Visibility to
/// the dashboard's AssistantOpen while also setting DataContext to the assistant, so the binding looked on the wrong
/// object, failed, and left it visible. These read MainWindow.xaml so the mistake can't come back.
/// </summary>
public class ChatUiTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XDocument MainWindow() => XDocument.Load(Path.Combine(Repo.Root, "src", "Monitor.App", "MainWindow.xaml"));

    private static XElement Named(XDocument d, string name) =>
        d.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);

    [Fact]
    public void Open_state_is_bound_on_an_element_that_keeps_the_dashboard_as_its_DataContext()
    {
        var d = MainWindow();
        var openBound = d.Descendants().Where(e => e.Attributes().Any(a => a.Value.Contains("Binding AssistantOpen"))).ToList();
        Assert.NotEmpty(openBound);
        foreach (var e in openBound)
        {
            Assert.Null(e.Attribute("DataContext"));
            // No ancestor switches the DataContext either (then AssistantOpen would be looked up on something else).
            Assert.DoesNotContain(e.Ancestors(), a => a.Attribute("DataContext") is not null);
        }
    }

    [Fact]
    public void The_chat_window_sits_inside_the_element_that_shows_and_hides_it()
    {
        var d = MainWindow();
        var host = Named(d, "AssistantHost");
        Assert.Contains("Binding AssistantOpen", (string?)host.Attribute("Visibility") ?? "");
        var chat = Named(d, "AssistantPanel");
        Assert.Contains(host, chat.Ancestors());
        Assert.Equal("{Binding Assistant}", (string?)chat.Attribute("DataContext"));
        Assert.Null(chat.Attribute("Visibility"));
    }

    [Fact]
    public void The_app_starts_with_the_chat_closed()
    {
        // Nothing opens it at start-up except the development render switch.
        var app = File.ReadAllText(Path.Combine(Repo.Root, "src", "Monitor.App", "App.xaml.cs"));
        var opens = app.Split('\n').Where(l => l.Contains("OpenAssistant")).ToList();
        Assert.All(opens, l => Assert.True(l.Contains("AskRequested") || l.Contains("OpenAssistantForRender"), l.Trim()));
        Assert.False(App.ViewModels.DashboardViewModel.SessionOpen);
    }
}

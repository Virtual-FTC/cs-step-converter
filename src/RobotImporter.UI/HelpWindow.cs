using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace RobotImporter.UI;

/// <summary>
/// How to use the program. The text is in Help.txt, which is built into the program: "# " starts a topic, "## " a heading,
/// "- " or "1. " a list item, "=> text | address" makes a link, and **this** is bold.
/// </summary>
public sealed class HelpWindow : Window
{
    readonly ListBox topics = new() { Background = Brushes.Transparent, Margin = new Thickness(6, 10) };
    readonly ScrollViewer page = new();

    public HelpWindow()
    {
        Title = "Robot Importer help";
        (Width, Height, MinWidth, MinHeight) = (860, 660, 560, 360);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        foreach (var topic in Regex.Split(Text(), @"^# ", RegexOptions.Multiline).Where(t => t.Trim() != ""))
        {
            var lines = topic.Split('\n').Select(l => l.TrimEnd()).ToArray();
            topics.Items.Add(new ListBoxItem { Content = new TextBlock { Text = lines[0], TextWrapping = TextWrapping.Wrap }, Tag = lines });
        }
        topics.SelectionChanged += (_, _) => { if (topics.SelectedItem is ListBoxItem { Tag: string[] lines }) { page.Content = Page(lines); page.Offset = default; } };
        topics.SelectedIndex = 0;

        var side = new Border { Width = 220, Child = topics, BorderThickness = new Thickness(0, 0, 1, 0), BorderBrush = new SolidColorBrush(Color.Parse("#30808080")) };
        DockPanel.SetDock(side, Dock.Left);
        Content = new DockPanel { Children = { side, page } };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    /// <summary>Goes to the topic whose title starts like this.</summary>
    public void Show(string topic)
    {
        int i = topics.Items.OfType<ListBoxItem>().ToList().FindIndex(t => ((string[])t.Tag!)[0].StartsWith(topic, StringComparison.Ordinal));
        if (i >= 0) topics.SelectedIndex = i;
    }

    static string Text()
    {
        using var file = typeof(HelpWindow).Assembly.GetManifestResourceStream("Help.txt")!;
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }

    Control Page(string[] lines)
    {
        var all = new StackPanel { Margin = new Thickness(26, 18, 26, 26), Spacing = 7, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        all.Children.Add(new TextBlock { Text = lines[0], FontSize = 23, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
        foreach (var line in lines.Skip(1).Where(l => l != ""))
        {
            if (line.StartsWith("## ")) all.Children.Add(new TextBlock { Text = line[3..], FontSize = 16, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) });
            else if (line.StartsWith("=> ") && line[3..].Split(" | ") is [var name, var address])
            {
                var link = new HyperlinkButton { Content = name, Padding = new Thickness(0, 2) };
                ToolTip.SetTip(link, address);
                link.Click += async (_, _) => await Launcher.LaunchUriAsync(new Uri(address));
                all.Children.Add(link);
            }
            else if (Regex.Match(line, @"^(-|\d+\.) (.*)$") is { Success: true } item)
            {
                var words = Words(item.Groups[2].Value);
                Grid.SetColumn(words, 1);
                all.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("24,*"), Children = { new TextBlock { Text = item.Groups[1].Value == "-" ? "•" : item.Groups[1].Value }, words } });
            }
            else all.Children.Add(Words(line));
        }
        return all;
    }

    static Control Words(string text)
    {
        var block = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 21, Inlines = new InlineCollection() };
        var pieces = text.Split("**");
        for (int i = 0; i < pieces.Length; i++) if (pieces[i] != "") block.Inlines.Add(new Run(pieces[i]) { FontWeight = i % 2 == 1 ? FontWeight.SemiBold : FontWeight.Normal });
        return block;
    }
}

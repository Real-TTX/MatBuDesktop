using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using MatDesktop;

namespace MatBuDesktop.Controls;

internal sealed record CardChoice(object Key, string Icon, string Title, string Text);

/// <summary>A few options side by side as cards, as in MatPaper and MatPhoto; the chosen one has the tint and the line of the accent.</summary>
internal sealed class ChoiceCards : ListBox
{
    public ChoiceCards(string name, IReadOnlyList<CardChoice> choices)
    {
        this.Themed("MatList");
        ItemsPanel = new FuncTemplate<Panel?>(() => new UniformGrid { Rows = 1 });
        ItemContainerTheme = new ControlTheme(typeof(ListBoxItem))
        {
            BasedOn = Ui.Theme("MatCardRow"),
            Setters = { new Setter(MarginProperty, new Thickness(0, 0, 10, 0)), new Setter(PaddingProperty, new Thickness(16, 14)) }
        };
        ItemTemplate = new FuncDataTemplate<CardChoice>((choice, _) => choice is null ? new Panel() : Card(choice), supportsRecycling: false);
        ItemsSource = choices;
        this.Named(name);
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    public object? Chosen
    {
        get => (SelectedItem as CardChoice)?.Key;
        set => SelectedItem = ItemsSource!.Cast<CardChoice>().FirstOrDefault(choice => choice.Key.Equals(value));
    }

    private static DockPanel Card(CardChoice choice)
    {
        var title = Ui.Text(choice.Title);
        title.FontWeight = FontWeight.SemiBold;
        var tile = MatLayout.IconTile(choice.Icon, 36, 18, MatTone.Accent).Docked(Dock.Left);
        (tile.VerticalAlignment, tile.Margin) = (VerticalAlignment.Top, new Thickness(0, 0, 12, 0));
        return new DockPanel { Children = { tile, new StackPanel { Spacing = 4, Children = { title, Ui.Text(choice.Text, "MatText.Muted") } } } }.Named(choice.Title);
    }
}

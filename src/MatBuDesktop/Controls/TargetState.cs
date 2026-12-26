using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace MatBuDesktop.Controls;

/// <summary>A target and how it is, for the title bar and the foot of the menu.</summary>
/// <param name="Colour">Of its dot; null for one that is not set up yet.</param>
/// <param name="Detail">More about it, for the tooltip.</param>
internal sealed record TargetState(string Icon, string Words, string? Colour, string Detail);

/// <summary>In the middle of the title bar: how things are, and the way to every target.</summary>
internal sealed class TargetChooser : Button
{
    private readonly Ellipse _dot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _words = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold, MaxWidth = 300, TextTrimming = TextTrimming.CharacterEllipsis };

    /// <param name="menu">The entries, made when it opens.</param>
    public TargetChooser(Func<IEnumerable<Control>> menu)
    {
        this.Themed("MatButton.Ghost");
        (HorizontalAlignment, VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        _words.Use(TextBlock.ForegroundProperty, "Mat.Text");
        Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _dot, _words, new MatIcon { Icon = "chevron-down", Size = 14 } } };
        Flyout = new FreshMenu(menu) { Placement = PlacementMode.Bottom };
    }

    protected override Type StyleKeyOverride => typeof(Button);

    public void Show(TargetState state)
    {
        _dot.Use(Shape.FillProperty, state.Colour ?? "Mat.TextFaint");
        _words.Text = state.Words;
        ToolTip.SetTip(this, state.Detail.Length > 0 ? state.Detail : null);
        this.Named(F("{0}: Ziele zeigen", "{0}: show the targets", state.Words));
    }
}

/// <summary>One target at the foot of the menu.</summary>
internal sealed class TargetLine : Button
{
    private readonly MatIcon _icon = new() { Size = 18 };
    private readonly Ellipse _dot = new() { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
    private readonly TextBlock _words = new() { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };

    public TargetLine(Action open)
    {
        this.Themed("MatButton.Ghost");
        (HorizontalAlignment, HorizontalContentAlignment, Padding) = (HorizontalAlignment.Stretch, HorizontalAlignment.Left, new Thickness(8, 0));
        Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Children = { new Panel { Children = { _icon, _dot } }, _words } };
        Click += (_, _) => open();
    }

    protected override Type StyleKeyOverride => typeof(Button);

    /// <summary>For tests.</summary>
    public string Words => _words.Text ?? "";

    /// <summary>In the folded menu only the icon and its dot are left.</summary>
    public bool IsFolded
    {
        set
        {
            _words.IsVisible = !value;
            HorizontalContentAlignment = value ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        }
    }

    public void Show(TargetState state)
    {
        (_icon.Icon, _words.Text, _dot.IsVisible) = (state.Icon, state.Words, state.Colour is not null);
        if (state.Colour is { } colour) _dot.Use(Shape.FillProperty, colour);
        ToolTip.SetTip(this, state.Detail);
        this.Named(state.Words);
    }
}

/// <summary>A menu whose entries are made each time it opens. (Entries put into the list of a <see cref="MenuFlyout"/> while it opens do not show.)</summary>
internal sealed class FreshMenu(Func<IEnumerable<Control>> make) : MenuFlyout
{
    private MenuFlyoutPresenter? _presenter;

    protected override Control CreatePresenter() => _presenter = new MenuFlyoutPresenter();

    protected override void OnOpening(System.ComponentModel.CancelEventArgs args)
    {
        _presenter!.ItemsSource = make().ToList();
        base.OnOpening(args);
    }
}

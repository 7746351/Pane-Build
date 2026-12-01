using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Pane.Hosting;
using Windows.Foundation;
using Windows.System;

namespace Pane.Views.Screenshot;

/// <summary>贴图右键菜单。宿主（App.ShowPinMenu）每次弹出前 <see cref="Apply"/> 当前那张贴图。</summary>
public sealed partial class PinMenuView : UserControl, IPanelView
{
    static readonly int[] Levels = [100, 80, 60, 40];
    public event EventHandler<Size>? SizeRequested;
    public event EventHandler? CloseRequested;
    public UIElement? DragRegion => null;
    readonly List<Grid> items;
    readonly List<Border> chips = [];
    int selected = -1;
    ScreenshotPinView? target;

    public PinMenuView()
    {
        InitializeComponent();
        items = Root.Children.OfType<Grid>().ToList();
        foreach (var item in items)
        {
            item.PointerEntered += (_, _) => Select(items.IndexOf(item));
            item.PointerExited += (_, _) => { if (selected == items.IndexOf(item)) Select(-1); };
            if ((string)item.Tag != "opacity") item.Tapped += (_, _) => Run((string)item.Tag);
        }
        Keys(CopyKeys, ["Ctrl", "+", "C"]);
        Keys(SaveKeys, ["Ctrl", "+", "S"]);
        Keys(CloseKeys, ["Esc"]);
        foreach (var level in Levels)
        {
            var chip = new Border
            {
                Width = 40, Height = 24, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1),
                Child = new TextBlock { Text = $"{level}%", FontFamily = ChipProto.FontFamily, FontSize = ChipProto.FontSize, Foreground = ChipProto.Foreground, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            chip.Tapped += (_, e) => { e.Handled = true; SetOpacity(level); };
            chip.PointerEntered += (_, _) => { if (chip.Tag is not true) chip.Background = HoverProto.Background; };
            chip.PointerExited += (_, _) => { if (chip.Tag is not true) chip.Background = Transparent; };
            chips.Add(chip);
            OpacityChips.Children.Add(chip);
        }
        KeyDown += OnKeyDown;
    }

    static readonly Brush Transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

    internal void Apply(ScreenshotPinView pin, bool canRecognize)
    {
        target = pin;
        RecognizeItem.Visibility = canRecognize ? Visibility.Visible : Visibility.Collapsed;
        UpdateChips();
        SizeRequested?.Invoke(this, PreferredSize);
    }

    internal ScreenshotPinView? Target => target;

    void UpdateChips()
    {
        int current = (int)Math.Round((target?.Opacity100 ?? 1) * 100);
        for (int i = 0; i < chips.Count; i++)
        {
            bool on = Levels[i] == current;
            chips[i].Tag = on;
            chips[i].Background = on ? SelectedProto.Background : Transparent;
            chips[i].BorderBrush = on ? SelectedProto.BorderBrush : Transparent;
        }
    }

    void SetOpacity(int level)
    {
        target?.SetOpacity(level / 100.0);
        UpdateChips();
    }

    public Size PreferredSize
    {
        get
        {
            double h = 12;
            foreach (var child in Root.Children)
            {
                if (child.Visibility != Visibility.Visible) continue;
                h += child is Grid ? 34 : 11;
            }
            return new Size(272, h);
        }
    }

    void Keys(StackPanel panel, string[] keys)
    {
        var text = ((TextBlock)KbdProto.Child).Style;
        foreach (var k in keys)
        {
            if (k == "+") { panel.Children.Add(new TextBlock { Text = "+", VerticalAlignment = VerticalAlignment.Center, FontFamily = PlusProto.FontFamily, FontSize = PlusProto.FontSize, Foreground = PlusProto.Foreground }); continue; }
            panel.Children.Add(new Border { Style = KbdProto.Style, VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Style = text, Text = k } });
        }
    }

    List<Grid> Visible => items.Where(i => i.Visibility == Visibility.Visible).ToList();

    void Select(int index)
    {
        selected = index;
        for (int i = 0; i < items.Count; i++)
            items[i].Background = i == index ? HoverProto.Background : Transparent;
    }

    void Move(int step)
    {
        var visible = Visible;
        int at = selected >= 0 ? visible.IndexOf(items[selected]) : (step > 0 ? -1 : 0);
        at = ((at + step) % visible.Count + visible.Count) % visible.Count;
        Select(items.IndexOf(visible[at]));
    }

    void Run(string id)
    {
        var pin = target;
        CloseRequested?.Invoke(this, EventArgs.Empty);
        if (pin == null) return;
        switch (id)
        {
            case "copy": pin.Copy(); break;
            case "save": pin.Save(); break;
            case "recognize": pin.Recognize(); break;
            case "reset": pin.ResetSize(); break;
            case "close": pin.Close(); break;
        }
    }

    void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool onOpacity = selected >= 0 && (string)items[selected].Tag == "opacity";
        switch (e.Key)
        {
            case VirtualKey.Down: Move(1); break;
            case VirtualKey.Up: Move(-1); break;
            case VirtualKey.Left or VirtualKey.Right when onOpacity:
            {
                int current = Array.IndexOf(Levels, (int)Math.Round((target?.Opacity100 ?? 1) * 100));
                int next = Math.Clamp((current < 0 ? 0 : current) + (e.Key == VirtualKey.Right ? 1 : -1), 0, Levels.Length - 1);
                SetOpacity(Levels[next]);
                break;
            }
            case VirtualKey.Enter when selected >= 0 && !onOpacity: Run((string)items[selected].Tag); break;
            case VirtualKey.Escape: CloseRequested?.Invoke(this, EventArgs.Empty); break;
            default: return;
        }
        e.Handled = true;
    }

    public void OnShowing(PanelShowContext context) => Select(-1);
    public void OnShown() => Focus(FocusState.Programmatic);
    public void OnHidden()
    {
        Select(-1);
        if (target != null) target.MenuOpen = false;
        target = null;
    }
}

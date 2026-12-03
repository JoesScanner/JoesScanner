using System.ComponentModel;
using Microsoft.Maui.Layouts;
using JoesScanner.Models;
using JoesScanner.Helpers;

namespace JoesScanner.Views.Controls;

// The Settings ScrollView owns scrolling. Reserve the full list extent while
// keeping only the visible native rows and a small overscan on either side.
public sealed class FilterRowsView : AbsoluteLayout
{
    private readonly List<VisualElement> ancestors = new();
    private readonly Label empty = new() { Text = "No systems or talkgroups." };
    private ScrollView? scroll;

    public static readonly BindableProperty ItemsSourceProperty = BindableProperty.Create(
        nameof(ItemsSource), typeof(IReadOnlyList<FilterRule>), typeof(FilterRowsView),
        propertyChanged: (view, _, _) => ((FilterRowsView)view).RefreshExtent());

    public IReadOnlyList<FilterRule>? ItemsSource
    {
        get => (IReadOnlyList<FilterRule>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public DataTemplate? ItemTemplate { get; set; }

    public FilterRowsView()
    {
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    private void Attach()
    {
        Detach();
        for (Element? parent = this; parent is VisualElement element; parent = parent.Parent)
        {
            if (element is ScrollView owner)
            {
                scroll = owner;
                owner.Scrolled += OnScrolled;
                owner.SizeChanged += OnViewportSizeChanged;
                break;
            }
            ancestors.Add(element);
            element.PropertyChanged += OnPositionChanged;
        }
        RefreshExtent();
    }

    private void Detach()
    {
        foreach (var element in ancestors)
            element.PropertyChanged -= OnPositionChanged;
        ancestors.Clear();
        if (scroll != null)
        {
            scroll.Scrolled -= OnScrolled;
            scroll.SizeChanged -= OnViewportSizeChanged;
            scroll = null;
        }
    }

    private void OnPositionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(Y) or nameof(IsVisible))
            RefreshRows();
    }

    private void OnScrolled(object? sender, ScrolledEventArgs args) => RefreshRows();
    private void OnViewportSizeChanged(object? sender, EventArgs args) => RefreshRows();

    private void RefreshExtent()
    {
        var count = ItemsSource?.Count ?? 0;
        HeightRequest = FilterRowLayout.Extent(count);
        if (count == 0)
        {
            Children.Clear();
            AbsoluteLayout.SetLayoutFlags(empty, AbsoluteLayoutFlags.WidthProportional);
            AbsoluteLayout.SetLayoutBounds(empty, new Rect(0, 0, 1, FilterRowLayout.RowHeight));
            Children.Add(empty);
        }
        else
            Children.Remove(empty);
        RefreshRows();
    }

    private void RefreshRows()
    {
        if (scroll == null || scroll.Height <= 0 || ItemsSource is not { Count: > 0 } rules || ItemTemplate == null)
            return;

        double top = scroll.ScrollY;
        foreach (var element in ancestors)
        {
            if (!element.IsVisible)
                return;
            top -= element.Y;
        }
        var (first, end) = FilterRowLayout.VisibleRange(rules.Count, top, scroll.Height);
        var needed = end - first;
        while (Children.Count > needed)
            Children.RemoveAt(Children.Count - 1);
        while (Children.Count < needed)
        {
            var row = (View)ItemTemplate.CreateContent();
            AbsoluteLayout.SetLayoutFlags(row, AbsoluteLayoutFlags.WidthProportional);
            Children.Add(row);
        }
        for (var index = first; index < end; index++)
        {
            var row = (View)Children[index - first];
            var bounds = new Rect(0, index * FilterRowLayout.Pitch, 1, FilterRowLayout.RowHeight);
            if (AbsoluteLayout.GetLayoutBounds(row) != bounds)
                AbsoluteLayout.SetLayoutBounds(row, bounds);
            if (!ReferenceEquals(row.BindingContext, rules[index]))
                row.BindingContext = rules[index];
        }
    }
}

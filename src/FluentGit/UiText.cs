using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;

namespace FluentGit;

public sealed class UiText : DependencyObject
{
    internal const int MinSize = 10, MaxSize = 24;
    public static readonly DependencyProperty BaseSizeProperty = DependencyProperty.RegisterAttached("BaseSize", typeof(double),
        typeof(UiText), new PropertyMetadata(0d, (d, e) => Bind((FrameworkElement)d, (double)e.NewValue)));
    public static double GetBaseSize(DependencyObject element) => (double)element.GetValue(BaseSizeProperty);
    public static void SetBaseSize(DependencyObject element, double value) => element.SetValue(BaseSizeProperty, value);

    // Header and row templates reserve the same space for dates, hashes and authors at every text size.
    public static readonly DependencyProperty ColumnWidthProperty = DependencyProperty.RegisterAttached("ColumnWidth", typeof(double),
        typeof(UiText), new PropertyMetadata(0d, (d, e) => ((FrameworkElement)d).SetBinding(FrameworkElement.WidthProperty,
            new Binding { Source = CodeTypeface.Interface, Path = new(nameof(CodeTypeface.Size)), Mode = BindingMode.OneWay,
                Converter = WidthAdjustment, ConverterParameter = (double)e.NewValue })));
    public static double GetColumnWidth(DependencyObject element) => (double)element.GetValue(ColumnWidthProperty);
    public static void SetColumnWidth(DependencyObject element, double value) => element.SetValue(ColumnWidthProperty, value);

    internal static T AtSize<T>(T element, double size) where T : FrameworkElement
    {
        SetBaseSize(element, size);
        return element;
    }

    private sealed class TextSizeAdjustment(bool forWidth = false) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) =>
            forWidth ? Math.Ceiling((double)parameter * (double)value / 14) : Math.Max(8d, (double)value + (double)parameter - 14);
        public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
    }
    private static readonly TextSizeAdjustment Adjustment = new();
    internal static void BindHeaderHeight(FrameworkElement heading) =>
        heading.SetBinding(FrameworkElement.MinHeightProperty, new Binding { Source = CodeTypeface.Interface,
            Path = new(nameof(CodeTypeface.HeaderHeight)), Mode = BindingMode.OneWay });
    private static readonly TextSizeAdjustment WidthAdjustment = new(forWidth: true);
    private static void Bind(FrameworkElement element, double baseSize)
    {
        var (family, size) = element switch
        {
            TextBlock => (TextBlock.FontFamilyProperty, TextBlock.FontSizeProperty),
            ContentPresenter => (ContentPresenter.FontFamilyProperty, ContentPresenter.FontSizeProperty),
            _ => (Control.FontFamilyProperty, Control.FontSizeProperty)
        };
        var face = CodeTypeface.Interface;
        element.SetBinding(family, new Binding { Source = face, Path = new(nameof(face.Family)), Mode = BindingMode.OneWay });
        element.SetBinding(size, new Binding { Source = face, Path = new(nameof(face.Size)), Mode = BindingMode.OneWay,
            Converter = Adjustment, ConverterParameter = baseSize });
    }

    // Apply native control styles once, including menus and dialogs in popup XAML trees.
    private static readonly DependencyProperty UseDefaultsProperty = DependencyProperty.RegisterAttached("UseDefaults", typeof(bool),
        typeof(UiText), new PropertyMetadata(false, (d, e) => { if ((bool)e.NewValue) ((FrameworkElement)d).Loaded += NativeLoaded; }));

    internal static void Install()
    {
        var resources = Application.Current.Resources;
        foreach (var type in new[] { typeof(Button), typeof(DropDownButton), typeof(ToggleButton), typeof(CheckBox), typeof(RadioButton),
            typeof(ToggleSwitch), typeof(TextBox), typeof(PasswordBox), typeof(ComboBox), typeof(ComboBoxItem), typeof(ListViewItem),
            typeof(MenuFlyoutItem), typeof(MenuFlyoutSubItem), typeof(ToggleMenuFlyoutItem), typeof(RadioMenuFlyoutItem),
            typeof(AppBarButton), typeof(ContentDialog), typeof(ToolTip) })
        {
            var style = new Style(type);
            if (resources.TryGetValue(type, out var original) || resources.TryGetValue("Default" + type.Name + "Style", out original))
                style.BasedOn = original as Style;
            style.Setters.Add(new Setter(UseDefaultsProperty, true));
            resources[type] = style;
        }
    }

    private static void NativeLoaded(object sender, RoutedEventArgs args)
    {
        var control = (Control)sender;
        control.Loaded -= NativeLoaded;
        // Editors that explicitly request a code face keep both of their font properties.
        if (GetBaseSize(control) == 0 && control.ReadLocalValue(Control.FontFamilyProperty) == DependencyProperty.UnsetValue)
            Bind(control, control.ReadLocalValue(Control.FontSizeProperty) is double size ? size : 14);
        if (control is not (ContentDialog or AppBarButton) || VisualTreeHelper.GetChildrenCount(control) == 0) return;
        var root = (FrameworkElement)VisualTreeHelper.GetChild(control, 0);
        void SetPart(string name, double size)
        {
            if (root.FindName(name) is FrameworkElement part) Bind(part, size);
        }
        if (control is ContentDialog)
        {
            SetPart("Title", 20); SetPart("Content", 14);
        }
        else
        {
            SetPart("TextLabel", 12); SetPart("OverflowTextLabel", 14);
        }
    }
}

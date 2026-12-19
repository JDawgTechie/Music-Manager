using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MusicManager;

public partial class TagFieldPickerWindow : Window
{
    internal TagFieldPickerWindow(Window owner, MusicTagField[] fields)
    {
        InitializeComponent();
        Owner = owner;
        WindowChromeService.Attach(this, Frame);
        FieldChoices.ItemsSource = fields;
        EmptyText.Visibility = fields.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        FieldChoices.SelectionChanged += FieldChoices_SelectionChanged;
    }

    internal MusicTagField[] SelectedFields => FieldChoices.SelectedItems.Cast<MusicTagField>()
        .OrderBy(field => FieldChoices.Items.IndexOf(field)).ToArray();

    private void FieldChoices_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int count = FieldChoices.SelectedItems.Count;
        AddButton.IsEnabled = count > 0;
        AddButton.Content = count > 1 ? "Add Fields" : "Add Field";
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (FieldChoices.SelectedItems.Count > 0) DialogResult = true;
    }

    private void FieldChoices_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && Keyboard.Modifiers == ModifierKeys.None &&
            e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(FieldChoices, source) is ListBoxItem)
            Add_Click(sender, e);
    }
}

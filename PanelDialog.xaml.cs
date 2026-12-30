using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DesktopLayoutAssistant;

public partial class PanelDialog : Window
{
    public PanelDialog(string heading, string description, string submit)
    {
        InitializeComponent();
        Title = $"DeskRecall · {heading}";
        Heading.Text = heading;
        Description.Text = description;
        Accept.Content = submit;
        MaxHeight = SystemParameters.WorkArea.Height * .94;
    }
    internal void EditName(string name)
    {
        Editor.Visibility = Visibility.Visible;
        Input.Text = name;
        Loaded += (_, _) => { Input.Focus(); Input.SelectAll(); };
    }
    internal void Settings(LayoutStore store)
    {
        Width = 630;
        Preferences.Visibility = Visibility.Visible;
        (store.Pulse ? Pulse : Arc).IsChecked = true;
        (store.CloseToTray ? Tray : Quit).IsChecked = true;
        (store.Ask ? Ask : Silent).IsChecked = true;
    }
    private void Validate(object sender, TextChangedEventArgs e) =>
        Accept.IsEnabled = !string.IsNullOrWhiteSpace(Input.Text);
    private void Submit(object sender, RoutedEventArgs e) => DialogResult = true;
    private void MoveDialog(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
    private void ChooseArc(object sender, MouseButtonEventArgs e) => Arc.IsChecked = true;
    private void ChoosePulse(object sender, MouseButtonEventArgs e) => Pulse.IsChecked = true;
}

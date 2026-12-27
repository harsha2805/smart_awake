using System.Windows;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfKey = System.Windows.Input.Key;

namespace SmartAwake;

public partial class SmartAwakeDialog : Window
{
    public bool Confirmed { get; private set; }

    private SmartAwakeDialog()
    {
        InitializeComponent();
        MouseLeftButtonDown += (_, _) => DragMove();
        KeyDown += OnKeyDown;
    }

    public static void ShowWarning(Window owner, string message, string title = "Warning")
    {
        var dialog = new SmartAwakeDialog();
        dialog.Owner = owner;
        dialog.TitleText.Text = title;
        dialog.MessageText.Text = message;
        dialog.PrimaryButton.Content = "OK";
        dialog.SecondaryButton.Visibility = Visibility.Collapsed;
        dialog.ShowDialog();
    }

    public static bool ShowConfirmation(Window owner, string message, string title = "Confirm",
        string yesText = "Yes", string noText = "No")
    {
        var dialog = new SmartAwakeDialog();
        dialog.Owner = owner;
        dialog.TitleText.Text = title;
        dialog.MessageText.Text = message;

        dialog.IconBorder.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "PrimarySoftBrush");
        dialog.IconPath.Data = System.Windows.Media.Geometry.Parse(
            "M 8 1 A 7 7 0 1 0 8 15 A 7 7 0 1 0 8 1 M 8 5 L 8 9 M 8 11 L 8 12");
        dialog.IconPath.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "PrimaryBrush");

        dialog.PrimaryButton.Content = yesText;
        dialog.SecondaryButton.Content = noText;
        dialog.SecondaryButton.Visibility = Visibility.Visible;

        dialog.ShowDialog();
        return dialog.Confirmed;
    }

    private void PrimaryButton_OnClick(object sender, RoutedEventArgs e)
    {
        Confirmed = true;
        Close();
    }

    private void SecondaryButton_OnClick(object sender, RoutedEventArgs e)
    {
        Confirmed = false;
        Close();
    }

    private void OnKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == WpfKey.Escape)
        {
            Confirmed = false;
            Close();
        }
    }
}

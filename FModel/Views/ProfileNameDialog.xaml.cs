using System.Windows;
using AdonisUI.Controls;

namespace FModel.Views;

public partial class ProfileNameDialog : AdonisWindow
{
    public string ProfileName { get; private set; }

    public ProfileNameDialog(string initialName = "")
    {
        InitializeComponent();
        ProfileName = initialName ?? string.Empty;
        ProfileNameBox.Text = ProfileName;
        Loaded += (_, _) =>
        {
            ProfileNameBox.Focus();
            ProfileNameBox.SelectAll();
        };
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var name = ProfileNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
            return;

        ProfileName = name;
        DialogResult = true;
        Close();
    }
}

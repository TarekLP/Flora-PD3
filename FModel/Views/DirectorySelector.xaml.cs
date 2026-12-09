using System;
using System.ComponentModel;
using System.Windows;
using FModel.Settings;
using FModel.ViewModels;
using Microsoft.Win32;
using Ookii.Dialogs.Wpf;
using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace FModel.Views;

/// <summary>
/// Logique d'interaction pour DirectorySelector.xaml
/// </summary>
public partial class DirectorySelector
{
    public DirectorySelector(GameSelectorViewModel gameSelectorViewModel)
    {
        DataContext = gameSelectorViewModel;
        InitializeComponent();

        Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            DetailsScroll.ScrollToTop();
            ApplyComboBoxColors();
        }));
        gameSelectorViewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GameSelectorViewModel.SelectedProfile))
            Dispatcher.BeginInvoke(new Action(() => DetailsScroll.ScrollToTop()));
    }

    private void OnClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnAddGame(object sender, RoutedEventArgs e)
    {
        if (DataContext is not GameSelectorViewModel gameLauncherViewModel)
            return;

        var folderBrowser = new VistaFolderBrowserDialog { ShowNewFolderButton = false };
        if (folderBrowser.ShowDialog() == true)
            gameLauncherViewModel.AddUndetectedDir(folderBrowser.SelectedPath);
    }

    private void OnBrowseDirectories(object sender, RoutedEventArgs e)
    {
        if (DataContext is not GameSelectorViewModel gameLauncherViewModel)
            return;

        var folderBrowser = new VistaFolderBrowserDialog { ShowNewFolderButton = false };
        if (folderBrowser.ShowDialog() == true)
            gameLauncherViewModel.SetSelectedDirectory(folderBrowser.SelectedPath);
    }

    private void OnBrowseMapping(object sender, RoutedEventArgs e)
    {
        if (DataContext is not GameSelectorViewModel gameLauncherViewModel || gameLauncherViewModel.MappingEndpoint == null)
            return;

        var dialog = new OpenFileDialog
        {
            Filter = "USMAP mapping (*.usmap)|*.usmap|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() == true)
        {
            gameLauncherViewModel.MappingEndpoint.FilePath = dialog.FileName;
            gameLauncherViewModel.MappingEndpoint.Overwrite = true;
        }
    }

    private void OnBrowseJmap(object sender, RoutedEventArgs e)
    {
        if (DataContext is not GameSelectorViewModel gameLauncherViewModel)
            return;

        var dialog = new OpenFileDialog
        {
            Filter = "JMAP mapping (*.jmap)|*.jmap|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() == true)
            gameLauncherViewModel.JmapPath = dialog.FileName;
    }

    private void OnAddCustomDirectory(object sender, RoutedEventArgs e)
    {
        if (DataContext is not GameSelectorViewModel gameLauncherViewModel)
            return;

        gameLauncherViewModel.AddCustomDirectory(NewDirectoryName.Text, NewDirectoryPath.Text);
        NewDirectoryName.Clear();
        NewDirectoryPath.Clear();
        UserSettings.Save();
    }

    private void OnRemoveCustomDirectory(object sender, RoutedEventArgs e)
    {
        if (DataContext is not GameSelectorViewModel gameLauncherViewModel ||
            sender is not FrameworkElement element ||
            element.DataContext is not CustomDirectory directory)
            return;

        gameLauncherViewModel.RemoveCustomDirectory(directory);
        UserSettings.Save();
    }

    private void OnRenameProfile(object sender, RoutedEventArgs e)
    {
        if (DataContext is not GameSelectorViewModel gameLauncherViewModel || gameLauncherViewModel.SelectedProfile == null)
            return;

        var dialog = new ProfileNameDialog(gameLauncherViewModel.SelectedProfile.Name) { Owner = this };
        if (dialog.ShowDialog() == true)
            gameLauncherViewModel.RenameSelectedProfile(dialog.ProfileName);
    }

    private void OnSaveProfile(object sender, RoutedEventArgs e)
    {
        if (DataContext is not GameSelectorViewModel gameLauncherViewModel)
            return;

        var dialog = new ProfileNameDialog(gameLauncherViewModel.SelectedProfile?.Name) { Owner = this };
        if (dialog.ShowDialog() == true)
            gameLauncherViewModel.SaveSelectedAsProfile(dialog.ProfileName);
    }

    private void OnDeleteDirectory(object sender, RoutedEventArgs e)
    {
        if (DataContext is not GameSelectorViewModel gameLauncherViewModel)
            return;

        gameLauncherViewModel.DeleteSelectedGame();
    }

    public void AddManualGame(string directory)
    {
        if (DataContext is GameSelectorViewModel gameLauncherViewModel)
            gameLauncherViewModel.AddUndetectedDir(directory);
    }

    private void ApplyComboBoxColors()
    {
        var text = TryFindResource("BrushWhite") as Brush ?? Brushes.White;
        var selection = TryFindResource("BrushLavender") as Brush;

        foreach (var combo in FindVisualChildren<ComboBox>(this))
        {
            combo.ApplyTemplate();
            combo.Foreground = text;
            TextElement.SetForeground(combo, text);

            if (combo.Template.FindName("PART_EditableTextBox", combo) is TextBox box)
            {
                box.Foreground = text;
                box.CaretBrush = text;
                if (selection != null)
                    box.SelectionBrush = selection;
            }
        }
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        if (root == null)
            yield break;

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                yield return match;

            foreach (var descendant in FindVisualChildren<T>(child))
                yield return descendant;
        }
    }
}

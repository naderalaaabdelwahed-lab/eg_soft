using System.Windows;
using System.Windows.Controls;
using System.IO;

namespace EGPOS.Desktop.Pages;

public partial class LoginPage : Page
{
    public event EventHandler? LoginSucceeded;

    public LoginPage()
    {
        InitializeComponent();
        LoadSavedEmail();
        EmailBox.Focus();
    }

    private static string SavedEmailPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EGSOFT", "saved-login.txt");

    private void LoadSavedEmail()
    {
        try
        {
            if (File.Exists(SavedEmailPath))
            {
                EmailBox.Text = File.ReadAllText(SavedEmailPath).Trim();
                RememberEmailCheck.IsChecked = !string.IsNullOrWhiteSpace(EmailBox.Text);
            }
        }
        catch { /* ignore local preference read errors */ }
    }

    private void SaveEmailPreference()
    {
        try
        {
            if (RememberEmailCheck.IsChecked == true)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SavedEmailPath)!);
                File.WriteAllText(SavedEmailPath, EmailBox.Text.Trim());
            }
            else if (File.Exists(SavedEmailPath)) File.Delete(SavedEmailPath);
        }
        catch { /* preference saving should not block login */ }
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        SaveEmailPreference();
        LoginButton.IsEnabled = false;
        StatusText.Text = "جارٍ التحقق من بيانات الدخول...";
        var result = await ApiSession.LoginAsync(EmailBox.Text.Trim(), PasswordInput.Password);
        if (result.Success)
        {
            PasswordInput.Clear();
            StatusText.Text = string.Empty;
            LoginSucceeded?.Invoke(this, EventArgs.Empty);
            return;
        }

        StatusText.Text = result.Error ?? "تعذر تسجيل الدخول.";
        LoginButton.IsEnabled = true;
    }
}
using System.Windows;
using System.Windows.Controls;

namespace EGPOS.Desktop.Pages;

public partial class LoginPage : Page
{
    public event EventHandler? LoginSucceeded;

    public LoginPage()
    {
        InitializeComponent();
        EmailBox.Focus();
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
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
using System.Diagnostics;
using System.Windows;
using System.Windows.Navigation;
using LinkedInManager.Services;

namespace LinkedInManager;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        Title = Loc.S("Hakkında", "About");
        TabAbout.Header = Loc.S("Hakkında", "About");
        TabInfo.Header = Loc.S("Bilgilendirme", "Info");
        TxtAboutTitle.Text = Loc.S("LinkedIn Bağlantı Yöneticisi", "LinkedIn Connection Manager");
        TxtAboutDesc.Text = Loc.S(
            "LinkedIn bağlantılarınızı yerel SQLite veritabanı üzerinde hızlıca filtrelemenizi, gruplamanızı, etkileşim geçmişine göre analiz etmenizi ve kontrollü şekilde yönetmenizi sağlayan masaüstü uygulaması.",
            "Desktop application to filter, group, analyze interaction history, and manage your LinkedIn connections locally on SQLite with embedded WebView2 preview.");
        TxtAuthor.Text = Loc.S("Geliştirici: Rahman Yazgan", "Author: Rahman Yazgan");
        TxtFeedbackIntro.Text = Loc.S(
            "Hataları bildirmek veya programa katkıda bulunmak için:",
            "To report issues or contribute to the project:");
        TxtPrivacyNote.Text = Loc.S(
            "Tüm verileriniz yalnızca kendi bilgisayarınızda saklanır.",
            "All your data stays strictly local on your machine.");
        BtnClose.Content = Loc.S("Kapat", "Close");
    }

    private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch { }
        e.Handled = true;
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
